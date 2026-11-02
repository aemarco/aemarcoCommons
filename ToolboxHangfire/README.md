# `aemarcoToolboxHangfire`

[![NuGet](https://img.shields.io/nuget/v/aemarcoToolboxHangfire.svg)](https://www.nuget.org/packages/aemarcoToolboxHangfire/)
![NuGet](https://img.shields.io/nuget/dt/aemarcoToolboxHangfire.svg)


## Overview


This package provides tooling around [Hangfire](https://www.hangfire.io/).
It wraps the Hangfire setup with opinionated defaults, and adds a few building blocks which come in handy once jobs get chained, deduplicated or scheduled.

- One setup call, which applies our defaults and registers the tools
- Lifecycle logging of all jobs, with the job id pushed into the Serilog log context
- Prevention of multiple queued instances of the same job (fingerprinted by job and parameters)
- A dummy starter job, as uniform parent for continuation chains
- Recurring schedules owned by modules, registered on startup and put into the local time zone


## Get Started

During startup of the app
```csharp
{
    services.SetupHangfireWithTools(
        (sp, config) => config
            .UseSqlServerStorage(connectionString)
            .UseHeatmapPage(),
        tools =>
        {
            tools.LogJobLifecycle = true;          //on by default
            tools.UpdateRecurringSchedule = false; //off by default
        });
}
```

The defaults are applied first, your configuration afterward, so anything specific (storage, dashboard pages, ...) goes into the first delegate.
Defaults are
- `LogEverythingFilter` as global filter (unless `LogJobLifecycle` is off)
- data compatibility level 1.8
- simple assembly name type serializer
- recommended serializer settings



## Job Lifecycle Logging
`LogEverythingFilter` logs every job from creation to completion, with job type, method and parameters as structured properties.
- creating, state changes and un-applied states on `Debug`
- created and performed on `Information`
- failed on `Warning`, including the exception

While a job is performing, `jobId` is pushed into the Serilog `LogContext`, so every log entry the job itself writes carries it as well.



## Disable Multiple Queued Items
Put `DisableMultipleQueuedItems` on a job method, and creating another instance of the same job gets canceled, as long as the first one holds its fingerprint.
Useful for recurring or event driven jobs, which may be triggered again before the previous run got to it.
```csharp
{
    [DisableMultipleQueuedItems]
    public async Task UpdateByCrawl(int girlId, CancellationToken token)
    {
        ...
    }
}
```

When creating gets canceled, Hangfire does not throw, but returns `null` as job id.
So callers which go on with the id (e.g. as parent for a continuation) have to handle that case.
```csharp
{
    var jobId = backgroundJobClient.Enqueue<MyService>(x => x.UpdateByCrawl(girlId, CancellationToken.None));
    if (jobId is null)
        return; //an instance is already queued
}
```

The fingerprint is built from the full job type name, method name and the parameter values (`ToString()`).
It lives in the Hangfire storage itself, so it works across all processes sharing that storage.

| Parameter | Default | Meaning |
|---|---|---|
| `jobLockTimeoutHours` | `1` | The fingerprint expires after this time, even when never released |
| `ignoreParameters` | `false` | Fingerprint by job type and method only, so any parameter values count as the same job |
| `preventionMode` | `CreatedTillPerformed` | Defines when the fingerprint gets released, see below |

`PreventionMode`
- `None` - no prevention at all
- `CreatedTillPerformed` - released once the job performed (succeeded or failed)
- `CreatedTillFinal` - released once the job reaches a final state, so it stays held through retries

A deleted job releases its fingerprint in every mode, since it never reaches performing.


### Fingerprinting parameters
Parameters are fingerprinted by `ToString()`, which is fine for simple types but not for complex ones.
`JsonFinger` fingerprints a parameter by its Json instead, optionally limited to the given properties.
`FingerIgnore` leaves a parameter out of the fingerprint entirely.
```csharp
{
    [DisableMultipleQueuedItems]
    public async Task Process(
        [JsonFinger] SomeRequest request,                           //all properties
        [JsonFinger(nameof(Item.Id), nameof(Item.Kind))] Item item, //only these properties
        [FingerIgnore] SomeSnapshot snapshot,                       //not considered
        CancellationToken token)
    {
        ...
    }
}
```



## Dummy Starter
`GetDummyStarter()` creates a job which is already succeeded, and returns its id.
A continuation on it starts right away, so a chain can be built uniformly, without special casing its first job.
```csharp
{
    var jobId = backgroundJobClient.GetDummyStarter();
    foreach (var step in steps)
    {
        var nextJobId = backgroundJobClient.ContinueJobWith<MyService>(
            jobId,
            x => x.Run(step, CancellationToken.None));

        //null when canceled by a filter, e.g. DisableMultipleQueuedItems - chain on the previous job
        jobId = nextJobId ?? jobId;
    }
}
```

Keep in mind that creating a job may get canceled by a filter (e.g. `DisableMultipleQueuedItems`), in which case Hangfire returns `null` as job id.
Passing that on as parent fails, so either fall back to the previous id as above, or stop the chain.



## Recurring Schedule
Modules which own recurring jobs implement `IUpdateHangfireRecurringSchedule` and register it in the IOC container.
```csharp
{
    public class MyModuleSchedule : IUpdateHangfireRecurringSchedule
    {
        public void UpdateRecurringSchedule(IRecurringJobManager manager)
        {
            manager.AddOrUpdate<MyService>(
                "my-job",
                x => x.Run(CancellationToken.None),
                Cron.Daily(3));
        }
    }
}
```

With `UpdateRecurringSchedule` enabled, a hosted service runs once on startup
- lets all registered `IUpdateHangfireRecurringSchedule` update their schedule
- puts **all** recurring jobs in the storage into the local time zone, keeping their misfire handling

Enable it only in the process which is supposed to own the schedule, not in every process sharing the storage.
