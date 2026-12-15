using System.Reflection;
using System.Runtime.InteropServices;
using MedalSync;
using MedalSync.Config;
using MedalSync.Launch;
using MedalSync.Platform;
using MedalSync.Util;

internal static class ConfigurationWizardTests
{
    /// <summary>Sign in through a fake provider: a failed sign-in blocks saving that remote; a later success fills the credential file.</summary>
    private static void SignIn(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "MedalSyncWizardSignIn-" + Guid.NewGuid().ToString("N"));
        var state = new LocalState(root);
        bool succeed = false;
        var calls = new List<(string Remote, CloudProvider? Provider, string? Config)>();
        string? signInRclone = null;
        try
        {
            using var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard(), signIn: (rclone, remote, provider, config, _) =>
            {
                signInRclone = rclone;
                calls.Add((remote, provider, config));
                return succeed ? new SignInResult(true, "Signed in: synthetic.", @"C:\Private\synthetic-rclone.conf")
                    : new SignInResult(false, "The sign-in did not pass the storage check: synthetic refusal. The credential file is unchanged.");
            });
            wizard.Show();
            var fields = Field<Dictionary<string, TextBox>>(wizard, "_fields");
            Field<ComboBox>(wizard, "_mode").SelectedIndex = 2;
            fields["remote"].Text = "gdrive:MedalSync";
            fields["account"].Text = "12345";
            var signIn = Field<Button>(wizard, "_signInButton");
            check(signIn.Visible && Hint(wizard, "signIn").Text.Contains("Testing status", StringComparison.Ordinal),
                "The wizard offers Sign in with the Google OAuth client guidance");
            Click(signIn);
            Until(() => !Field<bool>(wizard, "_busy"));
            check(calls.Single() == ("gdrive", CloudProvider.GoogleDrive, null), "Sign in uses the remote named in the storage field and the chosen provider");
            check(signInRclone == Environment.ExpandEnvironmentVariables(fields["rclone"].Text.Trim()), "Sign in uses the rclone executable read from its field");
            check(Hint(wizard, "signIn").Text.Contains("unchanged", StringComparison.Ordinal) && fields["cloudConfig"].Text.Length == 0,
                "A failed sign-in shows the check result and never fills the credential file");
            Click(Field<Button>(wizard, "_next"));
            Until(() => !Field<bool>(wizard, "_busy"));
            check(!Field<Button>(wizard, "_save").Enabled && Field<Label>(wizard, "_message").Text.Contains("did not pass the storage check", StringComparison.Ordinal),
                "The wizard never saves a configuration whose remote failed its sign-in check");
            succeed = true;
            Click(signIn);
            Until(() => !Field<bool>(wizard, "_busy"));
            check(fields["cloudConfig"].Text == @"C:\Private\synthetic-rclone.conf" && Hint(wizard, "signIn").Text.StartsWith("Signed in", StringComparison.Ordinal),
                "A passing sign-in fills the provider credential file");
            Click(Field<Button>(wizard, "_next"));
            Until(() => !Field<bool>(wizard, "_busy"));
            check(!Field<Label>(wizard, "_message").Text.Contains("did not pass the storage check", StringComparison.Ordinal),
                "After signing in again, review no longer refuses that remote");
            wizard.Close();
            check(!Directory.Exists(root), "Signing in through the wizard writes no Medal Sync state by itself");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    /// <summary>Every field links to a guide section that exists, and Get ID fills a new cloud library's journal ID.</summary>
    private static void HelpAndJournal(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "MedalSyncWizardHelp-" + Guid.NewGuid().ToString("N"));
        var state = new LocalState(root);
        var opened = new List<string>();
        var reserved = new List<(string Rclone, string Remote, string Config)>();
        ManualResetEventSlim? hold = null;
        try
        {
            using var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard(), openLink: opened.Add,
                reserveCloudJournal: (rclone, remote, config) =>
                {
                    hold?.Wait(TimeSpan.FromSeconds(10));
                    lock (reserved) reserved.Add((rclone, remote, config));
                    return "drive-synthetic-journal";
                });
            wizard.Show();
            var rows = (System.Collections.IDictionary)wizard.GetType().GetField("_rows", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(wizard)!;
            var links = rows.Keys.Cast<string>().Select(key => (Key: key, Link: Help(wizard, key))).ToList();
            var guides = wizard.Controls.OfType<Control>().SelectMany(Descendants).OfType<LinkLabel>().Where(l => !links.Any(r => r.Link == l)).ToList();
            check(guides.Count == 2, "The wizard links to the field guide and to choosing a storage mode");
            const string Commit = "70aba9a700c962e7612ec2134d8b1e1d3f5ecbae";
            check(WindowsConfigurationWizard.DocsUrlFor("1.6.0.00+" + Commit) == $"https://github.com/Larson-Logan/medal-sync/blob/{Commit}/docs/"
                && WindowsConfigurationWizard.DocsUrlFor("1.6.0.01-beta.8+" + Commit.ToUpperInvariant()).Contains("/blob/" + Commit + "/", StringComparison.Ordinal),
                "Guide links use the docs from the commit the build came from, whose sections exist");
            check(WindowsConfigurationWizard.DocsUrlFor("1.6.0.01-beta.8").Contains("/blob/dev/", StringComparison.Ordinal)
                && WindowsConfigurationWizard.DocsUrlFor("1.6.0.00").Contains("/blob/main/", StringComparison.Ordinal)
                && WindowsConfigurationWizard.DocsUrlFor("1.6.0.00+not-a-commit").Contains("/blob/main/", StringComparison.Ordinal)
                && WindowsConfigurationWizard.DocsUrlFor(null).Contains("/blob/main/", StringComparison.Ordinal),
                "Without a commit, betas link to dev and releases to main");
            check(System.Text.RegularExpressions.Regex.IsMatch(WindowsConfigurationWizard.DocsUrl, "/blob/[0-9a-f]{40}/docs/$"),
                "This build's guide links name its commit: " + WindowsConfigurationWizard.DocsUrl);
            foreach (var link in links.Select(l => l.Link).Concat(guides))
            {
                string url = (string)link.Tag!;
                check(url.StartsWith(WindowsConfigurationWizard.DocsUrl, StringComparison.Ordinal) && AnchorExists(url[WindowsConfigurationWizard.DocsUrl.Length..]),
                    "Guide link points to an existing docs heading: " + url);
                check(link.AccessibleName?.Length > 0, "Guide links are named for screen readers: " + url);
            }
            check(Help(wizard, "cache").Visible && !Help(wizard, "cloudJournal").Visible, "Learn more is shown only for the fields the mode shows");
            var cache = Help(wizard, "cache");
            typeof(LinkLabel).GetMethod("OnLinkClicked", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(cache, [new LinkLabelLinkClickedEventArgs(cache.Links[0])]);
            check(opened.SequenceEqual([WindowsConfigurationWizard.DocsUrl + "configuration.md#ssd-cache-folder"]), "Learn more opens that field's guide section");

            var fields = Field<Dictionary<string, TextBox>>(wizard, "_fields");
            Field<ComboBox>(wizard, "_mode").SelectedIndex = 2;
            var getId = Action(wizard, "cloudJournal")!;
            check(getId.Visible && getId.Enabled && Browse(wizard, "cloudJournal") is null, "A new cloud library offers Get ID for its journal");
            Click(getId);
            check(reserved.Count == 0 && Hint(wizard, "cloudJournal").Text.Contains("cloud storage folder first", StringComparison.Ordinal),
                "Get ID explains what to fill in before it contacts the provider");
            fields["remote"].Text = "gdrive:MedalSync";
            Click(getId);
            check(reserved.Count == 0 && Hint(wizard, "cloudJournal").Text.Contains("Sign in", StringComparison.Ordinal), "Get ID asks for a sign-in first");
            fields["cloudConfig"].Text = @"C:\Private\rclone.conf";
            Click(getId);
            Until(() => !Field<bool>(wizard, "_busy"));
            check(reserved.Single().Remote == "gdrive:MedalSync" && reserved[0].Config == @"C:\Private\rclone.conf"
                && fields["cloudJournal"].Text == "drive-synthetic-journal", "Get ID reserves a journal with the signed-in folder and fills the field");

            fields["cloudJournal"].Text = "";
            hold = new ManualResetEventSlim(false);
            Click(getId);
            fields["remote"].Text = "gdrive:OtherFolder";
            hold.Set();
            Until(() => !Field<bool>(wizard, "_busy"));
            check(fields["cloudJournal"].Text.Length == 0 && Hint(wizard, "cloudJournal").Text.Contains("changed", StringComparison.Ordinal),
                "A reservation made for a folder changed during the wait is not used");
            fields["remote"].Text = "gdrive:MedalSync";
            hold.Reset();
            Click(getId);
            Field<ComboBox>(wizard, "_identity").SelectedIndex = 1;
            fields["cloudJournal"].Text = "pasted-existing-journal";
            hold.Set();
            Until(() => !Field<bool>(wizard, "_busy"));
            check(reserved.Count == 3 && fields["cloudJournal"].Text == "pasted-existing-journal", "Switching to Join during the wait keeps the pasted journal ID");
            hold = null;
            Field<ComboBox>(wizard, "_identity").SelectedIndex = 1;
            check(!getId.Enabled, "A PC joining a library reuses the first PC's journal ID instead of reserving another");
            wizard.Close();
            check(!Directory.Exists(root), "Opening guides and getting a journal ID write no Medal Sync state");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// Cancel and Escape (a modal close reports CloseReason.None) never close the wizard while work runs, and a
    /// canceled Windows shutdown lets actions run again.
    /// </summary>
    private static void CancelAndShutdown(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "MedalSyncWizardCancel-" + Guid.NewGuid().ToString("N"));
        var state = new LocalState(root);
        int reserved = 0;
        using var hold = new ManualResetEventSlim(true);
        try
        {
            using var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard(), openLink: _ => { },
                reserveCloudJournal: (_, _, _) =>
                {
                    hold.Wait(TimeSpan.FromSeconds(10));
                    Interlocked.Increment(ref reserved);
                    return "drive-synthetic-journal";
                });
            wizard.Show();
            var fields = Field<Dictionary<string, TextBox>>(wizard, "_fields");
            Field<ComboBox>(wizard, "_mode").SelectedIndex = 2;
            fields["remote"].Text = "gdrive:MedalSync";
            fields["cloudConfig"].Text = @"C:\Private\rclone.conf";
            var getId = Action(wizard, "cloudJournal")!;
            var cancel = Field<Button>(wizard, "_cancel");
            check(ReferenceEquals(wizard.CancelButton, cancel) && cancel.Enabled, "Cancel is the wizard's Escape button and starts enabled");

            hold.Reset();
            Click(getId);
            check(Field<bool>(wizard, "_busy") && !cancel.Enabled, "Cancel is disabled while the wizard works");
            check(Closing(wizard, CloseReason.None) && Closing(wizard, CloseReason.UserClosing),
                "Cancel, Escape and the title bar cannot close the wizard while it works");
            hold.Set();
            Until(() => !Field<bool>(wizard, "_busy"));
            check(cancel.Enabled && !Closing(wizard, CloseReason.None) && !Closing(wizard, CloseReason.UserClosing),
                "Cancel works again once the work ends");
            check(reserved == 1 && fields["cloudJournal"].Text == "drive-synthetic-journal", "The work finished while closing was refused");

            fields["cloudJournal"].Text = "";
            _ = SendMessageW(wizard.Handle, 0x11, IntPtr.Zero, IntPtr.Zero);
            Click(getId);
            check(!Field<bool>(wizard, "_busy") && reserved == 1, "A Windows shutdown query stops new work");
            _ = SendMessageW(wizard.Handle, 0x16, IntPtr.Zero, IntPtr.Zero);
            check(!Field<bool>(wizard, "_ending"), "A canceled Windows shutdown ends the shutdown state");
            Click(getId);
            Until(() => !Field<bool>(wizard, "_busy"));
            check(reserved == 2 && fields["cloudJournal"].Text == "drive-synthetic-journal", "Actions run again after a canceled Windows shutdown");
            wizard.Close();
            check(!Directory.Exists(root), "Refusing to close and a canceled shutdown write no Medal Sync state");
        }
        finally
        {
            hold.Set();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Raises FormClosing as a close with this reason would, and returns whether the wizard refused it.</summary>
    private static bool Closing(Form form, CloseReason reason)
    {
        var closing = new FormClosingEventArgs(reason, false);
        typeof(Form).GetMethod("OnFormClosing", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(form, [closing]);
        return closing.Cancel;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private static IEnumerable<Control> Descendants(Control control) => control.Controls.OfType<Control>().SelectMany(Descendants).Prepend(control);

    /// <summary>GitHub's heading anchors: lower case, punctuation removed, spaces as hyphens.</summary>
    private static bool AnchorExists(string section)
    {
        string[] parts = section.Split('#', 2);
        string? repository = null;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null && repository is null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "global.json")) && File.Exists(Path.Combine(directory.FullName, "docs", "configuration.md")))
                repository = directory.FullName;
        if (repository is null) throw new DirectoryNotFoundException("Cannot locate the repository docs.");
        return File.ReadLines(Path.Combine(repository, "docs", parts[0]))
            .Where(line => line.StartsWith('#'))
            .Select(line => new string(line.TrimStart('#').Trim().ToLowerInvariant()
                .Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray()).Replace(' ', '-'))
            .Contains(parts[1]);
    }

    internal static void Run(Action<bool, string> check)
    {
        SignIn(check);
        HelpAndJournal(check);
        CancelAndShutdown(check);
        string root = Path.Combine(Path.GetTempPath(), "MedalSyncWizardTest-" + Guid.NewGuid().ToString("N"));
        var state = new LocalState(root);
        try
        {
            using (var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard()))
            {
                wizard.Show();
                var fields = Field<Dictionary<string, TextBox>>(wizard, "_fields");
                check(fields["coordination"].Text.Length == 0 && !fields["cloudJournal"].Visible && fields["copy"].Visible,
                    "Server mode starts without a local coordination default and hides the Drive journal");
                Field<ComboBox>(wizard, "_mode").SelectedIndex = 1;
                check(fields["coordination"].Text == Path.Combine(root, "coordination"), "Local mode fills the untouched coordination default");
                check(!fields["copy"].Visible && !fields["cloudJournal"].Visible && fields["remote"].Visible, "Local mode hides fields it never uses");
                check(Hint(wizard, "remote").Visible && Hint(wizard, "remote").Text.Contains(@"D:\MedalLibrary", StringComparison.Ordinal)
                    && fields["remote"].AccessibleDescription == Hint(wizard, "remote").Text, "Each field explains its mode-specific value to sighted and screen-reader users");
                check(Browse(wizard, "cache") is { Visible: true } cacheBrowse && cacheBrowse.AccessibleName == "Browse for SSD cache folder"
                    && Browse(wizard, "rclone")!.Visible && Browse(wizard, "capture") is null, "Path fields offer named Browse buttons; the not-yet-mounted capture drive does not");
                check(!Hint(wizard, "account").Visible || !Hint(wizard, "account").Text.Contains("Detected", StringComparison.Ordinal),
                    "Wizards with test validation never read the real Medal profile");
                fields["copy"].Text = @"E:\HiddenCopy";
                fields["cloudJournal"].Text = "hidden-cloud-journal-id";
                fields["account"].Text = "12345";
                fields["remote"].Text = @"D:\SyntheticMedia";
                fields["coordination"].Text = @"D:\SyntheticCoordination";
                fields["cache"].Text = @"E:\SyntheticCache";
                var candidate = wizard.Candidate();
                check(candidate.StorageMode == StorageMode.Local && candidate.LibraryId.Length == 32, "Native wizard builds a validated new local identity");
                check(candidate.Replication is null && candidate.CloudJournalId is null, "Values typed into hidden fields never reach the configuration");
                check(!candidate.BetaUpdates, "New wizard setups keep beta updates off by default");
                fields["copy"].Text = fields["cloudJournal"].Text = "";
                check(candidate.Mount.ControlPort == 53684, "New wizard setups leave rclone's browser sign-in port free");
                check(fields.Values.All(f => f.AccessibleName?.Length > 0 && f.TabStop), "Wizard text fields support native accessibility and keyboard traversal");
                Field<Button>(wizard, "_next").PerformClick();
                Until(() => !Field<bool>(wizard, "_busy"));
                check(Field<Button>(wizard, "_save").Enabled, "Review completed: " + Field<Label>(wizard, "_message").Text);
                var review = Field<TextBox>(wizard, "_review");
                check(review.Visible && review.ReadOnly && review.Text.Contains(state.ConfigPath, StringComparison.Ordinal), "Review displays the resolved state location and is read-only");
                check(wizard.AcceptButton is null && wizard.CancelButton is Button, "Review requires explicit save while Escape cancels");
                check(!Directory.Exists(root), "Native review does not create configuration, identity or journal");
                Field<Button>(wizard, "_back").PerformClick();
                fields["cache"].Text = @"M:\InvalidCache";
                Field<Button>(wizard, "_next").PerformClick();
                Until(() => Field<Button>(wizard, "_next").Enabled);
                check(!Field<Button>(wizard, "_save").Enabled && Field<Label>(wizard, "_message").Text.Contains("cacheRoot", StringComparison.Ordinal), "Invalid paths show an actionable native refusal before save");
                wizard.Close();
                check(!Directory.Exists(root), "Cancel after an invalid review leaves state absent");
                Directory.CreateDirectory(root);
                File.WriteAllBytes(state.ConfigPath, Json.Serialize(candidate));
            }
            var fresh = new LocalState(Path.Combine(root, "fresh"));
            using (var wizard = new WindowsConfigurationWizard(fresh, (_, _) => { }, () => new Guard(), () => "60098"))
            {
                wizard.Show();
                check(Field<Dictionary<string, TextBox>>(wizard, "_fields")["account"].Text == "60098"
                    && Hint(wizard, "account").Text.Contains("Detected", StringComparison.Ordinal), "A new setup fills the signed-in Medal account ID");
            }
            string? signedIn = null;
            using (var wizard = new WindowsConfigurationWizard(fresh, (_, _) => { }, () => new Guard(),
                () => signedIn ?? throw new UnsafeOperationException("Sign in to Medal with the shared account.")))
            {
                wizard.Show();
                var account = Field<Dictionary<string, TextBox>>(wizard, "_fields")["account"];
                check(account.Text.Length == 0 && Hint(wizard, "account").Text.Contains("Sign in to Medal", StringComparison.Ordinal),
                    "A missing signed-in account explains how to detect it");
                signedIn = "777";
                var detect = Action(wizard, "account")!;
                check(detect.Visible && detect.AccessibleName!.Contains("signed-in", StringComparison.Ordinal), "Detect is offered for a new setup");
                detect.PerformClick();
                check(account.Text == "777" && Hint(wizard, "account").Text.Contains("Detected", StringComparison.Ordinal), "Detect retries after signing in to Medal");
                Field<ComboBox>(wizard, "_mode").SelectedIndex = 2;
                check(Field<Dictionary<string, TextBox>>(wizard, "_fields")["cloudJournal"].Visible && !Browse(wizard, "remote")!.Visible && Browse(wizard, "copy")!.Visible,
                    "Google Drive mode shows its journal and local copy and does not browse for a Drive remote");
            }
            check(!Directory.Exists(fresh.Root), "Opening a new setup and detecting the account write nothing");
            byte[] original = File.ReadAllBytes(state.ConfigPath);
            var saved = MedalSyncConfig.Load(state.ConfigPath);
            File.WriteAllBytes(state.ConfigPath, Json.Serialize(saved with { Mount = saved.Mount with { ControlPort = 53682 } }));
            byte[] legacyOriginal = File.ReadAllBytes(state.ConfigPath);
            using (var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard(),
                () => throw new InvalidOperationException("An existing setup must not detect a replacement account.")))
            {
                wizard.Show();
                check(Action(wizard, "account") is null && Hint(wizard, "account").Text.Contains("existing setup", StringComparison.Ordinal),
                    "An existing setup keeps its account without detection");
                check(wizard.Candidate().Mount.ControlPort == 53682, "Editing an existing setup preserves its control port until explicitly changed while Ready");
                var fields = Field<Dictionary<string, TextBox>>(wizard, "_fields");
                check(fields["library"].ReadOnly && fields["account"].ReadOnly && !Field<ComboBox>(wizard, "_identity").Enabled, "Existing account and library identities cannot be replaced in the wizard");
                wizard.Close();
                check(File.ReadAllBytes(state.ConfigPath).SequenceEqual(legacyOriginal), "Cancel preserves the existing configuration byte-for-byte");
            }
            File.WriteAllBytes(state.ConfigPath, original);

            foreach (bool betaUpdates in new[] { true, false })
            {
                File.WriteAllBytes(state.ConfigPath, Json.Serialize(saved with { BetaUpdates = betaUpdates }));
                using var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard());
                wizard.Show();
                // An unrelated edit must retain the update preference through review, save and update checks.
                Field<NumericUpDown>(wizard, "_hours").Value = 6;
                Field<Button>(wizard, "_next").PerformClick();
                Until(() => !Field<bool>(wizard, "_busy"));
                check(Field<Button>(wizard, "_save").Enabled, "Existing setup can review an unrelated change");
                var review = Field<ConfigurationReview>(wizard, "_proposal");
                check(review.Config.BetaUpdates == betaUpdates, "Review retains the existing beta update preference");
                review.Save(true, (_, _) => { });
                var reloaded = MedalSyncConfig.Load(state.ConfigPath);
                check(reloaded.MaxSessionHours == 6 && reloaded.BetaUpdates == betaUpdates,
                    "Saving unrelated wizard changes preserves either beta update preference");
                check(ReleaseUpdate.BetaUpdatesEnabled(state.ConfigPath) == betaUpdates,
                    "Update checks honor the existing preference after a wizard save");
                wizard.Close();
            }
            File.WriteAllBytes(state.ConfigPath, original);

            var existing = MedalSyncConfig.Load(state.ConfigPath) with
            {
                Replication = new(null, @"C:\Synthetic\rclone.conf",
                    [new("nas2", "sftp-home:Medal") { Required = true }, new("cloud", "cloud:Medal")]),
            };
            File.WriteAllBytes(state.ConfigPath, Json.Serialize(existing));
            using (var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard()))
            {
                var candidate = wizard.Candidate();
                check(candidate.Replication!.Targets[0].Required && !candidate.Replication.Targets[1].Required,
                    "Editing an existing setup preserves required and optional cloud copies");
                var fields = Field<Dictionary<string, TextBox>>(wizard, "_fields");
                fields["targets"].Text = "NAS2=sftp-home:Medal new=folder\r\nrequired renamed=cloud:Medal";
                candidate = wizard.Candidate();
                check(candidate.Replication!.Targets.All(t => t.Required), "An unchanged name keeps its requirement without a prefix; a renamed target can be explicitly required");
                check(candidate.Replication.Targets[0].Remote == "sftp-home:Medal new=folder", "Remote folder spaces and equals signs survive parsing");
                var review = ConfigurationReview.Prepare(state, candidate, false, (_, _) => { });
                check(review.Text.Contains("NAS2 = sftp-home:Medal new=folder (required)", StringComparison.Ordinal)
                    && review.Text.Contains("'cloud' removed (was optional)", StringComparison.Ordinal)
                    && review.Text.Contains("'renamed' added (required)", StringComparison.Ordinal), "Review calls out renamed and removed targets and their requirements");
                fields["targets"].Text = "optional nas2=sftp-home:Medal\r\nrequired cloud=cloud:Medal\r\nnew=another:Medal";
                candidate = wizard.Candidate();
                check(!candidate.Replication!.Targets[0].Required && candidate.Replication.Targets[1].Required
                    && !candidate.Replication.Targets[2].Required, "Explicit prefixes change requirements and new targets default to optional");
                review = ConfigurationReview.Prepare(state, candidate, false, (_, _) => { });
                check(review.Text.Contains("'nas2' requirement changed: required -> optional", StringComparison.Ordinal)
                    && review.Text.Contains("'cloud' requirement changed: optional -> required", StringComparison.Ordinal), "Review calls out requirement changes in both directions");
                review.Save(true, (_, _) => { });
                check(MedalSyncConfig.Load(state.ConfigPath).Replication!.Targets.SequenceEqual(candidate.Replication.Targets), "Saving preserves reviewed target requirements");
                fields["targets"].Text = "";
                check(wizard.Candidate().Replication!.Targets.Count == 0, "All cloud targets can be explicitly removed");
            }
            foreach (double hours in new[] { 0.5, 2.5 })
            {
                File.WriteAllBytes(state.ConfigPath, Json.Serialize(existing with { MaxSessionHours = hours }));
                using var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard());
                wizard.Show();
                check(decimal.Parse(Field<NumericUpDown>(wizard, "_hours").Text) == (decimal)hours, "Fractional hours are displayed");
                var review = ConfigurationReview.Prepare(state, wizard.Candidate(), false, (_, _) => { });
                review.Save(true, (_, _) => { });
                check(MedalSyncConfig.Load(state.ConfigPath).MaxSessionHours == hours, "Saving without edits preserves fractional hours");
                wizard.Close();
            }
            foreach (double hours in new[] { 0.001, 2.555, double.Epsilon })
            {
                var unusual = existing with { MaxSessionHours = hours, Mount = existing.Mount with { CacheMaxGiB = 100001, MinFreeGiB = int.MaxValue } };
                File.WriteAllBytes(state.ConfigPath, Json.Serialize(unusual));
                using var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard());
                wizard.Show();
                check(Field<Label>(wizard, "_message").Text.Contains("original value is kept", StringComparison.Ordinal), "Values outside the display range show a preservation message");
                var candidate = wizard.Candidate();
                check(candidate.MaxSessionHours == hours && candidate.Mount == unusual.Mount, "Unedited values outside the display range are preserved");
                var review = ConfigurationReview.Prepare(state, candidate, false, (_, _) => { });
                review.Save(true, (_, _) => { });
                check(MedalSyncConfig.Load(state.ConfigPath).MaxSessionHours == hours
                    && MedalSyncConfig.Load(state.ConfigPath).Mount == unusual.Mount, "Saved out-of-range display values round-trip without loss");
                Field<NumericUpDown>(wizard, "_hours").Value = 1.25m;
                Field<NumericUpDown>(wizard, "_cacheLimit").Value = 30;
                Field<NumericUpDown>(wizard, "_reserve").Value = 40;
                candidate = wizard.Candidate();
                check(candidate.MaxSessionHours == 1.25 && candidate.Mount.CacheMaxGiB == 30 && candidate.Mount.MinFreeGiB == 40,
                    "Explicit numeric edits replace preserved values");
                wizard.Close();
            }
            using (var wizard = new WindowsConfigurationWizard(state, (_, _) => { }, () => new Guard()))
            {
                var fields = Field<Dictionary<string, TextBox>>(wizard, "_fields");
                Field<ComboBox>(wizard, "_mode").SelectedIndex = 2;
                fields["remote"].Text = "gdrive:MedalSync";
                fields["copy"].Text = @"E:\SyntheticPersistent";
                fields["cloudConfig"].Text = @"C:\Private\rclone.conf";
                fields["cloudJournal"].Text = "synthetic-cloud-journal-id";
                var cloud = wizard.Candidate();
                cloud.Validate();
                check(cloud.StorageMode == StorageMode.Cloud && cloud.CloudJournalId == "synthetic-cloud-journal-id",
                    "Native wizard retains Drive journal identity and configures cloud handoff without SMB");
                check(!fields["coordination"].Text.StartsWith(@"\\", StringComparison.Ordinal), "Cloud setup uses a local history cache");
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static T Field<T>(object view, string name) => (T)view.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(view)!;
    private static object RowFor(object view, string key)
    {
        var rows = (System.Collections.IDictionary)view.GetType().GetField("_rows", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(view)!;
        return rows[key]!;
    }
    private static T RowPart<T>(object view, string key, string part) => (T)RowFor(view, key).GetType().GetProperty(part)!.GetValue(RowFor(view, key))!;
    private static Label Hint(object view, string key) => RowPart<Label>(view, key, "Hint");
    private static LinkLabel Help(object view, string key) => RowPart<LinkLabel>(view, key, "Help");
    private static Button? Action(object view, string key) => (Button?)RowFor(view, key).GetType().GetProperty("Action")!.GetValue(RowFor(view, key));
    private static Button? Browse(object view, string key) => Action(view, key) is { Tag: not null } button ? button : null;
    private sealed class Guard : IDisposable { public void Dispose() { } }
    /// <summary>
    /// Clicks like a user inside a message loop. Without Application.Run, DoEvents can drop the WinForms synchronization
    /// context, so a later async handler would resume on the thread pool and race this test's checks.
    /// </summary>
    private static void Click(Button button)
    {
        if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext)
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        button.PerformClick();
    }

    private static void Until(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        do { Application.DoEvents(); if (ready()) return; Thread.Sleep(10); } while (DateTime.UtcNow < deadline);
        throw new TimeoutException("Native configuration review did not complete.");
    }
}
