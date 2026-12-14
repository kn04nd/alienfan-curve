using System.Diagnostics;
using System.Reflection;
using FanCurve;

const string Url = "http://127.0.0.1:5577";

using var mutex = new Mutex(true, @"Global\FanCurveAlienware", out bool firstInstance);
if (!firstInstance)
{
    OpenBrowser();
    return;
}

Awcc awcc;
HardwareInfo hw;
try
{
    awcc = new Awcc();
    hw = awcc.Discover();
    if (hw.Fans.Count == 0) throw new InvalidOperationException("The BIOS did not report any fans.");
}
catch (Exception ex)
{
    MessageBox.Show($"Could not access the Alienware thermal interface.\n\n{ex.Message}", "FanCurve",
        MessageBoxButtons.OK, MessageBoxIcon.Error);
    return;
}

var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FanCurve");
var store = new ConfigStore(Path.Combine(dataDir, "config.json"), hw);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // Task Scheduler starts us in System32; never depend on the working directory.
    ContentRootPath = AppContext.BaseDirectory,
});
builder.WebHost.UseUrls(Url);
// Reject other Host headers so a web page can't reach the API through DNS rebinding.
builder.Configuration["AllowedHosts"] = "127.0.0.1;localhost";
builder.Logging.ClearProviders();
builder.Logging.AddDebug();
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.NumberHandling = ConfigStore.Json.NumberHandling);
builder.Services.AddSingleton(awcc);
builder.Services.AddSingleton(hw);
builder.Services.AddSingleton(store);
builder.Services.AddSingleton<FanController>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FanController>());

var app = builder.Build();
var controller = app.Services.GetRequiredService<FanController>();

app.MapGet("/", () =>
{
    var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("index.html")!;
    return Results.Stream(stream, "text/html; charset=utf-8");
});
app.MapGet("/api/info", () => hw);
app.MapGet("/api/state", () => controller.State is { } s ? Results.Ok(s) : Results.NoContent());
app.MapGet("/api/history", () => controller.History());
app.MapGet("/api/config", () => store.Current);
app.MapPut("/api/config", (AppConfig cfg) => store.Update(cfg));
app.MapGet("/api/autostart", () => new { enabled = Autostart.IsEnabled() });
app.MapPut("/api/autostart", (AutostartRequest req) =>
{
    try
    {
        Autostart.Set(req.Enabled);
        return Results.Ok(new { enabled = Autostart.IsEnabled() });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

await app.StartAsync();

var trayThread = new Thread(() =>
{
    Application.EnableVisualStyles();
    Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
    Application.Run(new TrayContext(controller, OpenBrowser, () => app.Lifetime.StopApplication()));
});
trayThread.SetApartmentState(ApartmentState.STA);
trayThread.IsBackground = true;
trayThread.Start();

if (!args.Contains("--tray")) OpenBrowser();

await app.WaitForShutdownAsync();
Application.Exit();

static void OpenBrowser() => Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true });

record AutostartRequest(bool Enabled);
