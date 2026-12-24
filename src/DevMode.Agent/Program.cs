using System.Runtime.Versioning;
using DevMode.Agent;
using DevMode.Infrastructure.Windows;

[assembly: SupportedOSPlatform("windows")]

// Фоновый агент (аналог демона в Linux): восстанавливает систему после сбоя
// и сторожит память. В версии 0.2 к нему подключится трей через named pipe.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton(_ => new DevModeHost());
builder.Services.AddHostedService<CrashRecoveryService>();
builder.Services.AddHostedService<MemoryWatchdog>();

await builder.Build().RunAsync();
