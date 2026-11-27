namespace DispatchOS.Application.Background;

/// <summary>Unique identity of this process, used as lease and claim owner.</summary>
public sealed class WorkerIdentity
{
    public string Id { get; } = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..6]}";
}

public sealed class WorkerOptions
{
    public const string Section = "Workers";

    /// <summary>Run background workers inside this process (single-container deployments, tests).</summary>
    public bool Enabled { get; set; } = true;
    public TimeSpan OutboxPollInterval { get; set; } = TimeSpan.FromSeconds(1);
    public int OutboxBatchSize { get; set; } = 25;
    public int OutboxMaxAttempts { get; set; } = 8;
    public TimeSpan LateDeliveryInterval { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan StaleLocationInterval { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan MaintenanceInterval { get; set; } = TimeSpan.FromMinutes(15);
    public bool SimulationEnabled { get; set; } = true;
}
