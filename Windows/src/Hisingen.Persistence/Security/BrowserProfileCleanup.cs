namespace Hisingen.Persistence.Security;

public sealed class BrowserProfileCleanup(string directory)
{
    private readonly string directory = Path.GetFullPath(directory);

    private string Marker => directory + ".erase-pending";

    public bool Clear()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
            File.WriteAllText(Marker, string.Empty);
            return FinishPendingErase();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool Prepare()
    {
        try
        {
            _ = File.GetAttributes(Marker);
            return FinishPendingErase();
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool FinishPendingErase()
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }

            File.Delete(Marker);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
