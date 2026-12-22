namespace Asswipe.Server;

public class Program
{
    public static void Main(string[] args)
    {
        Console.WriteLine("=========================================");
        Console.WriteLine("     ASSWIPE ENGINE - DEDICATED SERVER   ");
        Console.WriteLine("=========================================");

        // 1. Instantiate and start the game server
        // --map <id>: a map from Assets/Maps (default: Arena).
        string map = GameServer.DefaultMap;
        int mapArg = Array.IndexOf(args, "--map");
        if (mapArg >= 0 && mapArg + 1 < args.Length) map = args[mapArg + 1];

        var server = new GameServer(map);
        server.Start();
        Console.WriteLine($"[Server] Accounts: {GameServer.AccountsPath}");
        Console.WriteLine("[Server] Console commands: accounts, admin <name|id>, unadmin <name|id>, exit.");

        // 2. Setup graceful shutdown synchronization
        using var shutdownEvent = new ManualResetEventSlim(false);

        // Catch Ctrl+C or terminal window close
        Console.CancelKeyPress += (sender, e) =>
        {
            e.Cancel = true; // Prevent immediate kill
            Console.WriteLine("\n[Server] Shutdown signal (Ctrl+C) received...");
            shutdownEvent.Set();
        };

        Console.WriteLine("\n[Server] Server is online. Press Ctrl+C or type 'exit' to shut down.\n");

        // 3. Optional: Allow typing 'exit' directly into the server console
        var consoleInputThread = new Thread(() =>
        {
            while (true)
            {
                string? input = Console.ReadLine();
                if (!string.IsNullOrEmpty(input) && input.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase))
                {
                    shutdownEvent.Set();
                    break;
                }
                if (!string.IsNullOrWhiteSpace(input)) server.NetworkManager.QueueCommand(input);
            }
        })
        {
            IsBackground = true,
            Name = "Server_Console_Input"
        };
        consoleInputThread.Start();

        // 4. Block the main thread until shutdown is triggered
        shutdownEvent.Wait();

        // 5. Clean teardown
        Console.WriteLine("[Server] Stopping server simulation and closing sockets...");
        server.Stop();
        Console.WriteLine("[Server] Shutdown complete. Goodbye!");
    }
}