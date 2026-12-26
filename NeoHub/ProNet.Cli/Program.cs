using System.Net;
using System.Text.Json;
using DSC.TLink.DLSProNet;

if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
{
    Console.WriteLine("""
    pronet info | read [--count N | --all] [--start N] [--buffer 1|2]
        [--mode hs3128|pronet] [--host IP] [--port N] [--panel ID] [--json] [--trace]
    Default: HS3128, port 3062, main buffer, newest 50 slots.
    Host: --host IP or DLS_HOST.
    Credentials: DLS_PANEL_ID, DLS_ACCOUNT, DLS_ACCESS_CODE or interactive prompts.
    Trace goes to stderr. Ctrl+C cancels. No automatic retries or counter writes.
    """);
    return 0;
}

try
{
    if (args[0] is not ("info" or "read")) throw new ArgumentException("Expected info or read. Use --help.");
    Dictionary<string,string> options = [];
    for (int i=1; i<args.Length; i++)
    {
        var key = args[i];
        if (key is "--json" or "--trace" or "--all") options.Add(key,"true");
        else if (key is "--host" or "--port" or "--panel" or "--buffer" or "--count" or "--start" or "--mode")
        {
            if (++i >= args.Length) throw new ArgumentException($"Missing value for {key}.");
            options.Add(key,args[i]);
        }
        else throw new ArgumentException("Unknown option. Use --help.");
    }
    if (options.ContainsKey("--all") && (options.ContainsKey("--count") || options.ContainsKey("--start")))
        throw new ArgumentException("--all cannot be combined with --count or --start.");
    var mode = options.GetValueOrDefault("--mode","hs3128") switch
    {
        "hs3128" => DlsMode.HS3128, "pronet" => DlsMode.ProNet,
        _ => throw new ArgumentException("Choose hs3128 or pronet.")
    };
    var host = IPAddress.Parse(options.GetValueOrDefault("--host") ?? Environment.GetEnvironmentVariable("DLS_HOST")
        ?? throw new ArgumentException("Provide --host IP or set DLS_HOST."));
    int port = int.Parse(options.GetValueOrDefault("--port","3062"));
    byte buffer = byte.Parse(options.GetValueOrDefault("--buffer","1"));
    int count = args[0] == "info" ? 0 : options.ContainsKey("--all") ? 65536 : int.Parse(options.GetValueOrDefault("--count","50"));
    ushort? start = options.TryGetValue("--start",out var value) ? ushort.Parse(value) : null;
    var settings = new DlsConnection
    {
        Address = host, Port = port, Mode = mode,
        PanelId = options.GetValueOrDefault("--panel") ?? Prompt("DLS_PANEL_ID", "Panel ID",false),
        Account = Prompt("DLS_ACCOUNT","TLink account",true),
        AccessCode = Prompt("DLS_ACCESS_CODE","DLS access code",true)
    };
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_,e) => { e.Cancel=true; stop.Cancel(); };
    Action<string>? trace = options.ContainsKey("--trace") ? Console.Error.WriteLine : null;
    var result = await new DLSProNetAPI().DownloadAsync(settings,buffer,count,start,trace,stop.Token);
    if (options.ContainsKey("--json")) Console.WriteLine(JsonSerializer.Serialize(result));
    else
    {
        Console.WriteLine(result.Info);
        foreach (var row in result.Events)
            Console.WriteLine($"{row.Loop,3}/{row.Index,-5} {row.PanelTime:yyyy-MM-dd HH:mm:ss} P{row.Partition,-2} {row.Code}  {row.Description}");
        Console.WriteLine($"{result.Events.Count} events in {result.SlotsRead} slots");
    }
    return 0;
}
catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled or timed out."); return 2; }
catch (Exception e) { Console.Error.WriteLine($"{e.GetType().Name}: {e.Message}"); return 1; }

static string Prompt(string name, string label, bool hidden)
{
    var env = Environment.GetEnvironmentVariable(name);
    if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
    if (Console.IsInputRedirected) throw new ArgumentException($"Set {name} before running with redirected input.");
    Console.Error.Write(label + ": ");
    if (!hidden) return Console.ReadLine()?.Trim() ?? "";
    var result = new System.Text.StringBuilder();
    while (true)
    {
        var k = Console.ReadKey(true);
        if (k.Key == ConsoleKey.Enter) break;
        if (k.Key == ConsoleKey.Backspace) { if (result.Length > 0) result.Length--; }
        else if (!char.IsControl(k.KeyChar)) result.Append(k.KeyChar);
    }
    Console.Error.WriteLine();
    return result.ToString();
}
