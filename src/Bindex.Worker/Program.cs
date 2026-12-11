using Bindex.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<SyncSchedulerOptions>(
    builder.Configuration.GetSection(SyncSchedulerOptions.SectionName));
builder.Services.AddHostedService<SyncScheduler>();

var host = builder.Build();
await host.RunAsync();
