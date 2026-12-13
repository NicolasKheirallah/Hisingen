using Hisingen.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 96: the Volvo onboarding dead-end. With no client registration stored, choosing Volvo
/// (either account type) refused Connect with an environment-variable list and offered no field
/// to enter the values. The sign-in page now carries credential entry for both variants, the
/// shell stores and rebuilds without a restart, and nothing logs the entered values. No WinUI
/// host exists in this harness, so the view-model seams are exercised directly and the page,
/// shell and composition wiring is pinned by source assertions.
/// </summary>
[TestClass]
public sealed class VolvoCredentialEntryTests
{
    private static SignInPage.SignInViewModel ViewModelFor(
        WelcomePage.VehicleBrandChoice brand, WelcomePage.SignInVariantChoice variant)
    {
        var flow = new WelcomePage.WelcomeViewModel();
        flow.ChooseBrand(brand);
        flow.OpenSignIn();
        flow.SelectVariant(variant);
        return new SignInPage.SignInViewModel(flow);
    }

    private static void Fill(SignInPage.SignInViewModel viewModel) =>
        (viewModel.VolvoClientId, viewModel.VolvoClientSecret, viewModel.VolvoApiKey) =
            ("client-id", "client-secret", "api-key");

    [TestMethod]
    public void CredentialPanelNeedsVolvoWithNoRegistrationForBothAccountTypes()
    {
        foreach (var variant in new[]
        {
            WelcomePage.SignInVariantChoice.WebLoopback,
            WelcomePage.SignInVariantChoice.DataPortal
        })
        {
            var volvo = ViewModelFor(WelcomePage.VehicleBrandChoice.Volvo, variant);
            Assert.AreEqual(Visibility.Collapsed, volvo.VolvoCredentialsVisibility,
                $"{variant}: a registration is assumed until the host says otherwise.");
            volvo.VolvoCredentialsNeeded = true;
            Assert.AreEqual(Visibility.Visible, volvo.VolvoCredentialsVisibility,
                $"{variant}: Volvo with no registration must offer the credential fields.");
            volvo.VolvoCredentialsNeeded = false;
            Assert.AreEqual(Visibility.Collapsed, volvo.VolvoCredentialsVisibility,
                $"{variant}: once a registration exists the panel hides.");
        }

        var polestar = ViewModelFor(
            WelcomePage.VehicleBrandChoice.Polestar, WelcomePage.SignInVariantChoice.WebLoopback);
        polestar.VolvoCredentialsNeeded = true;
        Assert.AreEqual(Visibility.Collapsed, polestar.VolvoCredentialsVisibility,
            "The panel is Volvo-only; Polestar sign-in needs no client registration here.");

        // The visibility rule itself names no variant, so neither account type can lose it.
        var page = AppSource("Views/SignInPage.xaml.cs");
        var rule = Slice(page,
            "public Visibility VolvoCredentialsVisibility =>",
            "public string VolvoCredentialsTitle");
        StringAssert.Contains(rule, "Visible(VolvoSelected && VolvoCredentialsNeeded)");
        Assert.IsFalse(rule.Contains("WebLoopback", StringComparison.Ordinal));
        Assert.IsFalse(rule.Contains("DataPortal", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SaveRequiresAllThreeValuesNonBlank()
    {
        var viewModel = ViewModelFor(
            WelcomePage.VehicleBrandChoice.Volvo, WelcomePage.SignInVariantChoice.DataPortal);
        Assert.IsFalse(viewModel.CanSaveVolvoCredentials);

        viewModel.VolvoClientId = "client-id";
        viewModel.VolvoClientSecret = "client-secret";
        Assert.IsFalse(viewModel.CanSaveVolvoCredentials, "Volvo also needs its VCC API key.");

        viewModel.VolvoApiKey = "   ";
        Assert.IsFalse(viewModel.CanSaveVolvoCredentials, "A blank API key is no key.");

        viewModel.VolvoApiKey = "api-key";
        Assert.IsTrue(viewModel.CanSaveVolvoCredentials);

        viewModel.VolvoClientSecret = " ";
        Assert.IsFalse(viewModel.CanSaveVolvoCredentials, "Blanking any field disables Save again.");
    }

    [TestMethod]
    public void SaveEventCarriesTrimmedValuesAndIncompleteInputRaisesNothing()
    {
        var viewModel = ViewModelFor(
            WelcomePage.VehicleBrandChoice.Volvo, WelcomePage.SignInVariantChoice.WebLoopback);
        var raised = new List<SignInPage.VolvoCredentialsRequest>();
        viewModel.VolvoCredentialsSaveRequested += (_, request) => raised.Add(request);

        viewModel.RequestSaveVolvoCredentials();
        Assert.AreEqual(0, raised.Count, "An incomplete registration must not reach the shell.");

        viewModel.VolvoClientId = "  client-id  ";
        viewModel.VolvoClientSecret = "\tclient-secret ";
        viewModel.VolvoApiKey = " api-key\n";
        viewModel.RequestSaveVolvoCredentials();

        Assert.AreEqual(1, raised.Count);
        Assert.AreEqual("client-id", raised[0].ClientId);
        Assert.AreEqual("client-secret", raised[0].ClientSecret);
        Assert.AreEqual("api-key", raised[0].ApiKey);
    }

    [TestMethod]
    public void ReportedSuccessClearsFieldsHidesPanelAndEnablesConnect()
    {
        foreach (var variant in new[]
        {
            WelcomePage.SignInVariantChoice.WebLoopback,
            WelcomePage.SignInVariantChoice.DataPortal
        })
        {
            var viewModel = ViewModelFor(WelcomePage.VehicleBrandChoice.Volvo, variant);
            viewModel.VolvoCredentialsNeeded = true;
            Fill(viewModel);

            Assert.IsFalse(viewModel.CanConnect,
                $"{variant}: Connect stays unavailable until the registration is saved.");
            StringAssert.Contains(viewModel.ConnectReasonText, "Volvo developer credentials");

            viewModel.ReportVolvoCredentialsSaved();

            Assert.AreEqual(string.Empty, viewModel.VolvoClientId);
            Assert.AreEqual(string.Empty, viewModel.VolvoClientSecret);
            Assert.AreEqual(string.Empty, viewModel.VolvoApiKey);
            Assert.IsFalse(viewModel.VolvoCredentialsNeeded);
            Assert.AreEqual(Visibility.Collapsed, viewModel.VolvoCredentialsVisibility);
            Assert.IsTrue(viewModel.CanConnect,
                $"{variant}: after the save, Connect is the reader's to choose.");
            Assert.AreEqual(string.Empty, viewModel.ConnectReasonText);
        }
    }

    [TestMethod]
    public void ReportedErrorKeepsEnteredValuesAndStaysNeeded()
    {
        var viewModel = ViewModelFor(
            WelcomePage.VehicleBrandChoice.Volvo, WelcomePage.SignInVariantChoice.DataPortal);
        viewModel.VolvoCredentialsNeeded = true;
        Fill(viewModel);

        viewModel.ReportVolvoCredentialsError("The credentials could not be saved. Nothing changed.");

        StringAssert.Contains(viewModel.VolvoCredentialsError, "could not be saved");
        Assert.AreEqual(Visibility.Visible, viewModel.VolvoCredentialsErrorVisibility);
        Assert.AreEqual("client-secret", viewModel.VolvoClientSecret,
            "A failed save keeps the entered values so the reader can correct them.");
        Assert.IsTrue(viewModel.VolvoCredentialsNeeded);
        Assert.AreEqual(Visibility.Visible, viewModel.VolvoCredentialsVisibility);
        Assert.IsFalse(viewModel.CanConnect);
    }

    [TestMethod]
    public void SignInPageXamlHasPasswordFieldsAndGatedSaveForBothVariants()
    {
        var xaml = AppSource("Views/SignInPage.xaml");
        var code = AppSource("Views/SignInPage.xaml.cs");

        StringAssert.Contains(xaml, "x:Name=\"VolvoCredentialsPanel\"");
        StringAssert.Contains(xaml, "Visibility=\"{Binding VolvoCredentialsVisibility}\"");
        StringAssert.Contains(xaml, "x:Name=\"VolvoClientIdBox\"");
        StringAssert.Contains(xaml,
            "Text=\"{Binding VolvoClientId, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"");
        StringAssert.Contains(xaml, "<PasswordBox");
        StringAssert.Contains(xaml, "x:Name=\"VolvoClientSecretBox\"");
        StringAssert.Contains(xaml,
            "Password=\"{Binding VolvoClientSecret, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"");
        StringAssert.Contains(xaml, "x:Name=\"VolvoApiKeyBox\"");
        StringAssert.Contains(xaml,
            "Password=\"{Binding VolvoApiKey, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"");
        StringAssert.Contains(xaml, "Click=\"OnSaveVolvoCredentialsClick\"");
        StringAssert.Contains(xaml, "IsEnabled=\"{Binding CanSaveVolvoCredentials}\"");
        Assert.AreEqual(2, CountOccurrences(xaml, "<PasswordBox"),
            "Secret and API key are password fields; the client ID stays a visible text field.");
        StringAssert.Contains(code, "private void OnSaveVolvoCredentialsClick(object sender, RoutedEventArgs e)");
    }

    [TestMethod]
    public void HostWiringStoresRebuildsSwapsAndNeverLogsCredentialValues()
    {
        var shell = AppSource("MainWindow.SignIn.cs");
        Assert.IsFalse(shell.Contains(
                "VOLVO_CLIENT_ID, VOLVO_CLIENT_SECRET and VOLVO_VCC_API_KEY", StringComparison.Ordinal),
            "The refusal banner must not send the reader to environment variables again.");
        StringAssert.Contains(shell,
            "Enter your Volvo developer credentials on this page, then try Connect again.");
        StringAssert.Contains(shell, "page.VolvoCredentialsSaveRequested += OnVolvoCredentialsSaveRequested;");
        StringAssert.Contains(shell, "signInPage.SetVolvoCredentialsNeeded(volvoSignIn is null);");
        StringAssert.Contains(shell, "internal void SetVolvoSignIn(VolvoSignInHost? host)");

        // Both Volvo variants reach the shared Begin: the Polestar portal keeps its gate, and
        // the Volvo branch no longer sits behind a variant refusal.
        StringAssert.Contains(shell,
            "request.Brand == WelcomePage.VehicleBrandChoice.Polestar");

        var handler = Slice(shell,
            "private void OnVolvoCredentialsSaveRequested",
            "private void RefuseSignIn");
        StringAssert.Contains(handler, "SaveVolvoCredentialsHandler");
        StringAssert.Contains(handler, "signInPage?.ReportVolvoCredentialsSaved();");
        Assert.IsFalse(handler.Contains("LogSignIn", StringComparison.Ordinal),
            "The save handler must never log credential values.");

        var composition = AppSource("App.Composition.cs");
        var save = Slice(composition,
            "internal (bool Saved, string? Error) SaveVolvoCredentials(",
            "private async Task<(bool Ok, string Message)> ConnectPolestarDataPortalAsync(");
        StringAssert.Contains(save, "ProviderClientCredentialsStore.Write(");
        StringAssert.Contains(save, "RebuildVolvoRegistration()");
        StringAssert.Contains(save, "StartupLog.Write(\"volvo-credentials-save\", exception)");

        // The rebuild swaps every startup capture, not only the sign-in host.
        var rebuild = Slice(composition,
            "internal bool RebuildVolvoRegistration()",
            "/// <summary>Stores the Volvo registration entered on the sign-in page");
        StringAssert.Contains(rebuild, "providers?.Register(new VolvoProviderAdapter(");
        StringAssert.Contains(rebuild, "built.Provider, EnabledFeaturesOf");
        StringAssert.Contains(rebuild, "window?.SetVolvoSignIn(built.SignIn);");
        StringAssert.Contains(rebuild, "created.AttachCommandPath(router, verifier, sink);");

        // Startup and save share one construction site.
        var build = Slice(composition,
            "internal (VolvoProvider Provider, VolvoSignInHost SignIn)? BuildVolvoRegistration()",
            "/// <summary>Rebuilds the Volvo registration from protected storage");
        StringAssert.Contains(build, "ResolveVolvoClientCredentials(");

        // The page itself writes and logs nothing.
        var page = AppSource("Views/SignInPage.xaml.cs");
        Assert.IsFalse(page.Contains("StartupLog", StringComparison.Ordinal));
        Assert.IsFalse(page.Contains("ProviderClientCredentialsStore", StringComparison.Ordinal));
    }

    private static int CountOccurrences(string source, string needle)
    {
        var count = 0;
        var at = 0;
        while ((at = source.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }

        return count;
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Start marker not found: {startMarker}");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"End marker not found after {startMarker}: {endMarker}");
        return source[start..end];
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string RepositoryRoot()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root not found from the test assembly.");
    }
}
