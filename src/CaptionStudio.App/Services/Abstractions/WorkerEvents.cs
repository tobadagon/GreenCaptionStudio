using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>Raised when a worker delivers a recognized caption line or its translation.</summary>
public sealed class CaptionReceivedEventArgs(WorkerConfiguration worker, CaptionMessage message) : EventArgs
{
    public WorkerConfiguration Worker { get; } = worker;

    public CaptionMessage Message { get; } = message;
}

/// <summary>Raised when a worker changes lifecycle state.</summary>
public sealed class WorkerStateChangedEventArgs(WorkerConfiguration worker, ServiceState oldState, ServiceState newState) : EventArgs
{
    public WorkerConfiguration Worker { get; } = worker;

    public ServiceState OldState { get; } = oldState;

    public ServiceState NewState { get; } = newState;
}