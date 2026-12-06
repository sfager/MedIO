using MedIO.Mllp.Validation;

// Usage: validation interop [mirthApiUrl] [hostNameMirthUsesToReachThisMachine]
var command = args.Length > 0 ? args[0] : "help";
switch (command)
{
    case "interop":
        return await Interop.RunAsync(args.Length > 1 ? args[1] : "https://localhost:18443", args.Length > 2 ? args[2] : "host.docker.internal");
    default:
        Console.WriteLine("commands: interop [mirthApiUrl] [hostFromContainer]");
        return 2;
}
