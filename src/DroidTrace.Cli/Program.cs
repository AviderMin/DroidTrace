using System.Text;
using DroidTrace.Cli;

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var engine = new DroidTraceEngine();
return await CliRunner.ExecuteAsync(args, engine, Console.In, Console.Out, Console.Error, cts.Token);
