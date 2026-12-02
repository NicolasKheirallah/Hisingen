namespace Hisingen.Persistence.Commands;

/// <summary>
/// The owner-check policy, kept apart from the platform prompt so it can be tested without a
/// window. The preference is read on every command, so changing it needs no restart.
/// </summary>
public sealed class DeviceOwnerVerifier(
    Func<bool> requireForEveryCommand,
    Func<CancellationToken, Task<bool>> challenge,
    Func<CommandRequest, CancellationToken, Task<bool>>? commandChallenge = null) : IOwnerVerifier
{
    public bool RequiredForEveryCommand => requireForEveryCommand();

    /// <summary>
    /// Always challenges: the authority only asks when a command needs the owner, so the
    /// preference can widen that set but never waive it.
    /// </summary>
    public Task<bool> VerifyAsync(CancellationToken cancellationToken) =>
        VerifyChallengeAsync(challenge, cancellationToken);

    /// <summary>
    /// Asks the scoped challenge when the shell supplied one, so the prompt can name the command
    /// and the masked vehicle. A missing scoped challenge falls back to the generic one.
    /// </summary>
    public Task<bool> VerifyAsync(CommandRequest request, CancellationToken cancellationToken) =>
        commandChallenge is { } withCommand
            ? VerifyChallengeAsync(token => withCommand(request, token), cancellationToken)
            : VerifyAsync(cancellationToken);

    private static async Task<bool> VerifyChallengeAsync(
        Func<CancellationToken, Task<bool>> run, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            var verified = await run(cancellationToken).ConfigureAwait(false);
            return verified && !cancellationToken.IsCancellationRequested;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Adapter for the authority's callback overload. The shell passes this method and keeps
    /// ownership of the Windows Hello prompt; the authority only receives the yes/no answer.
    /// </summary>
    public Task<bool> ConfirmAsync(
        CommandConfirmationRequest request, CancellationToken cancellationToken) =>
        VerifyAsync(cancellationToken);
}
