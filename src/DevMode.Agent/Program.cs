using System.Runtime.Versioning;
using DevMode.Agent;
using DevMode.Application;
using DevMode.Infrastructure.Windows;

[assembly: SupportedOSPlatform("windows")]

// Фоновый агент (аналог демона в Linux): восстанавливает систему после сбоя,
// следит за памятью, температурой и перерывами, включает авто-режим и режим от батареи,
// присылает отчёт в Telegram (если включено)
// и отвечает трею и консоли через именованный канал.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton(_ => new DevModeHost());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AgentEvents>();
builder.Services.AddSingleton(sp => new AutoModeDecider(sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(sp => new BatteryModeDecider(sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(sp =>
{
    var host = sp.GetRequiredService<DevModeHost>();
    return new AgentRequestHandler(host.Modes, host.Profiles, host.Metrics, host.Temperature, host.Stats,
        sp.GetRequiredService<AutoModeDecider>(), sp.GetRequiredService<AgentEvents>(), sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<BatteryModeDecider>(), host.Trimmer);
});
builder.Services.AddHostedService<CrashRecoveryService>();
builder.Services.AddHostedService<PipeServerService>();
builder.Services.AddHostedService<MonitorService>();
builder.Services.AddHostedService<TelegramService>();

await builder.Build().RunAsync();
