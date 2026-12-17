using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Integration;

public class StdioStartupTests
{
    [TestCase(null, null, null, TestName = "Stdio_Default")]
    [TestCase("SSE", "sTdIo", null, TestName = "Stdio_EnvironmentAliasOverridesJson")]
    [TestCase("Http", "SSE", "Stdio", TestName = "Stdio_CommandLineOverridesEnvironment")]
    public async Task HandshakeAndListToolsWithoutHttpListener(string? fileMode, string? envMode, string? cliMode)
    {
        // A web host would fail to start if it tried to bind the same port.
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        var directory = Directory.CreateTempSubdirectory("netstone-stdio-");
        var settingsPath = Path.Combine(directory.FullName, "appsettings.json");
        try
        {
            if (fileMode != null)
                File.WriteAllText(settingsPath, JsonSerializer.Serialize(new { TransportType = fileMode }));

            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = directory.FullName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
            start.ArgumentList.Add($"--urls=http://{occupied.LocalEndpoint}");
            if (cliMode != null) start.ArgumentList.Add($"--TransportType={cliMode}");
            start.Environment.Remove("TransportType");
            start.Environment["TRANSPORT_TYPE"] = envMode;
            start.Environment["Logging__LogLevel__Default"] = "Trace";
            // Keep the startup download offline, including on hosts with a configured proxy.
            start.Environment["https_proxy"] = "http://127.0.0.1:1";
            start.Environment["no_proxy"] = "";

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var ct = timeout.Token;
            using var server = Process.Start(start)!;
            var logs = server.StandardError.ReadToEndAsync(ct);
            try
            {
                await server.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
                using var init = JsonDocument.Parse(await server.StandardOutput.ReadLineAsync(ct) ?? "");
                Assert.AreEqual("2025-11-25", init.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());

                await server.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
                await server.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
                using var list = JsonDocument.Parse(await server.StandardOutput.ReadLineAsync(ct) ?? "");
                Assert.IsTrue(list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                    .Any(tool => tool.GetProperty("name").GetString() == "get_market_price"));

                server.StandardInput.Close();
                await server.WaitForExitAsync(ct);
                Assert.AreEqual(0, server.ExitCode, await logs);
                Assert.AreEqual("", await server.StandardOutput.ReadToEndAsync(ct));
            }
            finally
            {
                if (!server.HasExited)
                {
                    server.Kill();
                    await server.WaitForExitAsync();
                }
            }
        }
        finally
        {
            File.Delete(settingsPath);
            directory.Delete();
        }
    }
}
