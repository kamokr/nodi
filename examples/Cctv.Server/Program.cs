using Examples;
using Nodi;

// Once, to create the database, the key file and the first administrator:  dotnet run -- set-up admin
// Then, to run the server:                                                dotnet run
var builder = WebApplication.CreateBuilder(args);   // ports, TLS and logging are ASP.NET Core's settings (appsettings.json)

var folder = Path.GetFullPath(builder.Configuration["Folder"] ?? "nodi-example");
foreach (var name in new[] { "data", "keys", "backups" })
    Directory.CreateDirectory(Path.Combine(folder, name));

builder.AddNodi(new RunSettings
    {
        Database = Path.Combine(folder, "data", "cctv.db"),
        KeyFile = Path.Combine(folder, "keys", "cctv.key"),   // never in the folder of the database or of the backups
        Backups = new(Path.Combine(folder, "backups")),
    })
    .Load(Cctv.Module)
    .Handle<IdentifyHandler>(Cctv.Identify)
    .Run<Recorders>();
builder.Services.AddSingleton<IDevices, SimulatedDevices>();

var app = builder.Build();

if (args is ["set-up", var login, ..])   // other arguments are settings, such as --Folder=...
{
    Console.Write("Password, or nothing to generate one: ");
    var typed = Console.ReadLine();
    var administrator = await app.SetUpServerAsync(login, string.IsNullOrEmpty(typed) ? null : typed);
    Console.WriteLine($"{administrator.Login} signs in with the password {administrator.Password}");
    return;
}

app.MapNodi();    // POST /sign-in, GET /health and /connect, and /files/...
await app.RunAsync();
