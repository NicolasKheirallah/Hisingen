namespace Hisingen.App;

public sealed partial class App
{
    /// <summary>Opens a Car section from a Now attention row. False when no window is mounted.</summary>
    internal bool OpenCarSection(string anchorId) => window?.OpenCarSection(anchorId) == true;
}
