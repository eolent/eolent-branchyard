using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Environments.Application.Engine;

/// <summary>One clone the engine makes for a built component: the repository at exactly one commit, in its own directory.</summary>
/// <param name="Name">The engine's name for the clone (unique per environment and component).</param>
/// <param name="CloneUrl">The repository's clone address, as <c>sources</c> knows it.</param>
/// <param name="Branch">The branch the commit was resolved from.</param>
/// <param name="Commit">The commit to check out.</param>
/// <param name="Directory">The absolute directory on the server the clone goes to; the rendering builds from it.</param>
public sealed record EngineClone(string Name, string CloneUrl, string Branch, string Commit, string Directory);

/// <summary>What the engine is asked to run for one deployment.</summary>
/// <param name="StackName">The engine's name for the environment's running files.</param>
/// <param name="ComposeText">The rendering, with the real secret values.</param>
/// <param name="Clones">The clones to make before the build, one per built component.</param>
/// <param name="OneTimeServices">The services that run to completion (the template's one-time steps): their exited containers do not count against the environment's observed state.</param>
public sealed record EngineDeployment(string StackName, string ComposeText, IReadOnlyList<EngineClone> Clones, IReadOnlyList<string> OneTimeServices);

/// <summary>How a deployment at the engine ended.</summary>
/// <param name="Succeeded">Whether the clones, the build and the start all succeeded.</param>
/// <param name="FailureCode">A stable code when it failed.</param>
/// <param name="FailureText">The engine's error text when it failed (redacted by the caller before it is stored).</param>
/// <param name="EngineUpdateId">The engine's record of the run that ended it.</param>
/// <param name="LogTail">The end of the engine's log of the run (every stage, its output), as the engine gave it; the caller redacts the secrets and cuts it before it is stored (PRD D2, D5).</param>
public sealed record EngineOutcome(bool Succeeded, string? FailureCode, string? FailureText, string? EngineUpdateId, string? LogTail = null);

/// <summary>What the engine has under Branchyard's naming (PRD M1): the names of its stacks and of its clones.</summary>
/// <param name="Stacks">The stacks whose names start with <see cref="EnvironmentService.EngineNamePrefix"/>.</param>
/// <param name="Clones">The clones (repositories) whose names start with it.</param>
public sealed record EngineInventory(IReadOnlyList<string> Stacks, IReadOnlyList<string> Clones);

/// <summary>The use of one disk of the engine's server (PRD M2).</summary>
/// <param name="Mount">The mount point.</param>
/// <param name="UsedGb">The used part in GB.</param>
/// <param name="TotalGb">The size in GB.</param>
public sealed record EngineDisk(string Mount, double UsedGb, double TotalGb);

/// <summary>A failure to talk to the engine (unreachable, refused, not configured, an answer that cannot be read). The message is for the record; it never holds a credential.</summary>
public sealed class EngineException : Exception
{
    /// <summary>Creates the failure.</summary>
    public EngineException(string code, string message, Exception? innerException = null)
        : base(message, innerException) => Code = code;

    /// <summary>Creates the failure with the default code.</summary>
    public EngineException()
        : this("Environments.Engine.Failed", "The engine failed.")
    {
    }

    /// <summary>Creates the failure with the default code.</summary>
    public EngineException(string message)
        : this("Environments.Engine.Failed", message)
    {
    }

    /// <summary>Creates the failure with the default code.</summary>
    public EngineException(string message, Exception innerException)
        : this("Environments.Engine.Failed", message, innerException)
    {
    }

    /// <summary>A stable code.</summary>
    public string Code { get; } = "Environments.Engine.Failed";
}

/// <summary>
/// The container engine (module map section 5): one interface, one implementation per engine (Komodo first). The engine clones, builds and runs; Branchyard decides what. Every call is safe to repeat:
/// a clone or a stack that exists is replaced, a removal of something that is gone succeeds.
/// </summary>
public interface IEnvironmentEngine
{
    /// <summary>Makes the clones, writes the stack and deploys it (build included), and waits until the engine says how it ended.</summary>
    Task<EngineOutcome> DeployAsync(EngineDeployment deployment, CancellationToken cancellationToken);

    /// <summary>Stops the environment's containers and keeps its data (PRD E6). Stopping a stack that is stopped or not there is not an error.</summary>
    Task StopAsync(string stackName, CancellationToken cancellationToken);

    /// <summary>Stops and removes the stack's containers, then the stack and the clones (PRD E6).</summary>
    Task DestroyAsync(string stackName, IReadOnlyList<string> cloneNames, CancellationToken cancellationToken);

    /// <summary>The engine's state of the stack, one of <see cref="Domain.ObservedStates"/>. A one-time service whose container exited with an error makes a running stack degraded.</summary>
    Task<string> GetStateAsync(string stackName, IReadOnlyList<string> oneTimeServices, CancellationToken cancellationToken);

    /// <summary>Asks the engine to remove the images no container uses and the build cache (PRD M2). A failure is an <see cref="EngineException"/>.</summary>
    Task PruneAsync(CancellationToken cancellationToken);

    /// <summary>The disks of the engine's server with their use (PRD M2). It changes nothing.</summary>
    Task<IReadOnlyList<EngineDisk>> DisksAsync(CancellationToken cancellationToken);

    /// <summary>What the engine has under Branchyard's naming, to compare with the records (PRD M1). It changes nothing.</summary>
    Task<EngineInventory> ListAsync(CancellationToken cancellationToken);
}
