using MedIO.Mllp.Validation;

// Usage: validation interop [mirthApiUrl] [hostNameMirthUsesToReachThisMachine]
var command = args.Length > 0 ? args[0] : "help";
switch (command)
{
    case "interop":
        return await Interop.RunAsync(args.Length > 1 ? args[1] : "https://localhost:18443", args.Length > 2 ? args[2] : "host.docker.internal");
    case "load":
        // load <port,port,port> [partners=5] [ratePerPartner=100] [seconds=60] [targetP95Ms=10]
        Load.Retries = args.Length > 6 ? int.Parse(args[6]) : 0;
        return await Load.RunAsync(args[1].Split(',').Select(int.Parse).ToArray(), args.Length > 2 ? int.Parse(args[2]) : 5, args.Length > 3 ? int.Parse(args[3]) : 100, TimeSpan.FromSeconds(args.Length > 4 ? int.Parse(args[4]) : 60), args.Length > 5 ? double.Parse(args[5]) : 10);
    case "purge-servicebus":
        return await PurgeServiceBus.RunAsync(args[1], args[2]);
    case "servicebus-direct":
        return await ServiceBusDirect.RunAsync(args[1], args[2], int.Parse(args[3]), int.Parse(args[4]));
    default:
        Console.WriteLine("commands: interop [mirthApiUrl] [hostFromContainer]");
        return 2;
}
