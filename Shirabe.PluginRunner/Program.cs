using System.IO.Pipes;

using Shirabe.PluginRunner;

// Started by Shirabe with the handles of two pipes: the one to read from and the one to write to.
if (args.Length != 2)
{
    Console.Error.WriteLine("This program runs a plugin for Shirabe and is started by it.");
    return 64;
}

var input = new AnonymousPipeClientStream(PipeDirection.In, args[0]);
var output = new AnonymousPipeClientStream(PipeDirection.Out, args[1]);
await new Runner(input, output).RunAsync().ConfigureAwait(false);

// Not a return: a thread the plugin left behind would keep the process alive.
Environment.Exit(0);
return 0;