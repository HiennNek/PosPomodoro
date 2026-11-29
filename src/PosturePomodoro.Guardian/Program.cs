using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Core.Settings;
using PosturePomodoro.Guardian;
using PosturePomodoro.Guardian.Logging;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = GuardianConstants.ServiceName;
});

builder.Services.AddSingleton<GuardianOptions>();
builder.Services.AddSingleton(sp =>
    new SettingsStore(sp.GetRequiredService<GuardianOptions>().DataDirectory));
builder.Services.AddSingleton(sp =>
    new TimerStateStore(sp.GetRequiredService<GuardianOptions>().DataDirectory));
builder.Services.AddSingleton<GuardianState>();
builder.Services.AddSingleton<CommandRouter>();
builder.Services.AddSingleton<PipeServer>();
builder.Services.AddSingleton<AgentSupervisor>();
builder.Services.AddHostedService<GuardianWorker>();

builder.Logging.SetMinimumLevel(LogLevel.Information);
try
{
    var logDirectory = Path.Combine(new GuardianOptions().DataDirectory, "logs");
    builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(logDirectory, "guardian.log")));
}
catch (Exception ex)
{
    Console.Error.WriteLine($"File logging unavailable: {ex.Message}");
}

var host = builder.Build();
await host.RunAsync();
