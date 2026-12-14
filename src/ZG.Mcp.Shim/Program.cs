using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ZG.Mcp.Shim
{
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

            if (ClientCliCommands.IsSubcommand(args))
            {
                return ClientCliCommands.Execute(args, Console.Out, Console.Error);
            }

            if (!ShimOptions.TryParse(args, out ShimOptions options, out string error))
            {
                await Console.Error.WriteLineAsync("ZG MCP: " + error).ConfigureAwait(false);
                return ShimRunner.ExitBadArgs;
            }

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            var runner = new ShimRunner();
            return await runner.RunAsync(options, Console.In, Console.Out, Console.Error, cts.Token).ConfigureAwait(false);
        }
    }
}
