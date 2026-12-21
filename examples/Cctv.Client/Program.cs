using Examples;
using Strom;

// With the example server running:  dotnet run -- https://localhost:5001 admin
var server = new StromServer(new Uri(args.ElementAtOrDefault(0) ?? "https://localhost:5001"));
var login = args.ElementAtOrDefault(1) ?? "admin";
Console.Write($"Password of {login}: ");
var password = Console.ReadLine() ?? "";

var signedIn = await StromClient.SignInAsync(server, login, password);
await using var connection = await StromClient.ConnectAsync(server, signedIn.Token);   // completes once the copy holds the account's whole view
Reader copy() => connection.Copy;

// The copy applies each change message, and then raises Changed.
connection.Changed += (_, change) =>
{
    foreach (var fact in change.Facts.Where(f => f.Property == Cctv.State.Name))
        if (copy().Find(fact.Node) is { } node && node.Get(Cctv.State) != RecorderState.Unknown)
            Console.WriteLine($"{node.Get(Core.Name)} is {node.Get(Cctv.State)}");
};

// An ambit for the recorders, created once.
var site = copy().Get(Core.RootId).Children.FirstOrDefault(n => n.Type == Core.Ambit && n.Get(Core.Name) == "Example site")?.Id;
if (site is null)
{
    var created = Uuid.Empty;
    await connection.WriteAsync(w => created = w.Create(Core.Ambit, Core.RootId, v => v.Set(Core.Name, "Example site")));
    site = created;
}

// A recorder with four channels, in one commit.
var number = copy().Get(site.Value).Children.Count() + 1;
var recorder = Uuid.Empty;
await connection.WriteAsync(w =>
{
    recorder = w.Create(Cctv.Recorder, site.Value, v => v
        .Set(Core.Name, $"Recorder {number}")
        .Set(Cctv.Host, $"10.0.0.{number}")
        .Set(Cctv.Password, new Secret("the recorder's password")));
    foreach (var camera in Enumerable.Range(1, 4))
        w.Create(Cctv.Channel, recorder, v => v.Set(Core.Name, $"Camera {camera}"));
});

// When WriteAsync returns, the copy already holds the commit.
Show(copy().Get(site.Value), 0);

var answer = await connection.InvokeAsync(recorder, Cctv.Identify);
Console.WriteLine($"Firmware of Recorder {number}: {answer.Results.Get(Cctv.Firmware)}");

Console.WriteLine("The server sets the states of the recorder and its channels in a moment. Press Enter to stop.");
Console.ReadLine();

static void Show(Node node, int depth)
{
    var password = node.Has(Cctv.Password) ? ", with a password" : "";   // an account reads only that there is one
    Console.WriteLine($"{new string(' ', 2 * depth)}{node.Get(Core.Name)} ({node.Type.Name}{password})");
    foreach (var child in node.Children.OrderBy(c => c.Get(Core.Name)))
        Show(child, depth + 1);
}
