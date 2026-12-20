using Bindex.Data;
using Bindex.Pipeline;
using Bindex.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddBindexData(
    builder.Configuration.GetConnectionString("Bindex")
        ?? throw new InvalidOperationException("Connection string 'Bindex' is missing."));
builder.Services.AddBindexPipeline();
builder.Services.Configure<SyncSchedulerOptions>(
    builder.Configuration.GetSection(SyncSchedulerOptions.SectionName));
builder.Services.AddHostedService<SyncScheduler>();
builder.Services.Configure<Bindex.Data.Sync.AuditRetentionOptions>(
    builder.Configuration.GetSection(Bindex.Data.Sync.AuditRetentionOptions.SectionName));
builder.Services.AddHostedService<AuditRetentionJob>();

var host = builder.Build();
await host.RunAsync();
