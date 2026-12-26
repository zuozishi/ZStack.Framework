using ZStack.Database.Deploy;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    stop.Cancel();
};
return Cli.Run(args, Console.Out, Console.Error, stop.Token);
