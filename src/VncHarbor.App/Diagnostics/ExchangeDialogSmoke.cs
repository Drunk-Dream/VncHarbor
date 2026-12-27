using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VncHarbor.App.Localization;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Exercise actual modal exchange forms with isolated synthetic data only.</summary>
internal static class ExchangeDialogSmoke
{
    internal static void Run(Window owner, SmokeScreenshots screenshots)
    {
        var beforeLanguage = Loc.CurrentCulture.Name;
        var beforeDark = Equals(Application.Current.Resources["ThemeName"], ShellViewModel.DarkTheme);
        void SetLook(LanguagePreference language, bool dark)
        {
            Loc.Apply(language);
            ThemePalette.Apply(Application.Current.Resources, dark);
        }
        try
        {
            SetLook(LanguagePreference.English, false);
            using (var plain = new ExchangePasswordDialog(exporting: true) { Owner = owner })
            {
                Require(Modal(plain, () =>
                {
                    Require(plain.IncludePasswords.IsChecked == false &&
                        plain.PlainWarning.IsVisible && !plain.PasswordFields.IsVisible &&
                        plain.ConfirmButton.IsEnabled, "Export defaults to plain metadata with explicit warning");
                    CheckLayout(plain.Root, plain.ConfirmButton, plain.CancelButton);
                    screenshots.Capture(plain.Root, "exchange-export-plain-en-light.png", SmokeScreenshots.Kind.Settings);
                    Click(plain.ConfirmButton);
                }) && plain.TakePassphrase() is null, "Plain confirmation does not supply a password");
            }

            SetLook(LanguagePreference.SimplifiedChinese, true);
            using (var encrypted = new ExchangePasswordDialog(exporting: true) { Owner = owner, Width = 520 })
            {
                Require(Modal(encrypted, () =>
                {
                    encrypted.IncludePasswords.IsChecked = true;
                    Sync(encrypted.Root);
                    Require(encrypted.PasswordFields.IsVisible && !encrypted.PlainWarning.IsVisible &&
                        !encrypted.ConfirmButton.IsEnabled, "Encrypted export requires a separate passphrase");
                    encrypted.SecretBox.Password = "sample export only";
                    encrypted.ConfirmationBox.Password = "not the same";
                    Require(!encrypted.ConfirmButton.IsEnabled && encrypted.Feedback.Text == Loc.Get("Exchange_PassphraseMismatch"),
                        "Nonmatching passphrases cannot be accepted");
                    encrypted.ConfirmationBox.Password = "sample export only";
                    Require(encrypted.ConfirmButton.IsEnabled && encrypted.Feedback.Text.Length == 0 &&
                        AutomationProperties.GetName(encrypted.SecretBox) == Loc.Get("Exchange_Passphrase"),
                        "Matching passphrase and localized accessible label");
                    CheckLayout(encrypted.Root, encrypted.ConfirmButton, encrypted.CancelButton);
                    screenshots.Capture(encrypted.Root, "exchange-export-encrypted-zh-dark.png", SmokeScreenshots.Kind.Settings);
                    encrypted.IncludePasswords.IsChecked = false;
                    using (var cleared = encrypted.SecretBox.SecurePassword)
                    using (var clearedConfirmation = encrypted.ConfirmationBox.SecurePassword)
                        Require(cleared.Length == 0 && clearedConfirmation.Length == 0,
                            "Switching to standard export clears both secret fields");
                    encrypted.IncludePasswords.IsChecked = true;
                    encrypted.SecretBox.Password = encrypted.ConfirmationBox.Password = "sample export only";
                    Click(encrypted.ConfirmButton);
                }), "Encrypted export can be accepted");
                using var phrase = encrypted.TakePassphrase();
                Require(phrase is { Length: 18 } && encrypted.TakePassphrase() is null, "Secure passphrase ownership is transferred once");
            }

            SetLook(LanguagePreference.English, false);
            using (var unlock = new ExchangePasswordDialog(exporting: false) { Owner = owner })
            {
                Require(!Modal(unlock, () =>
                {
                    Require(!unlock.IncludePasswords.IsVisible && unlock.PasswordFields.IsVisible &&
                        !unlock.ConfirmationFields.IsVisible && !unlock.ConfirmButton.IsEnabled,
                        "Import unlock prompts for one passphrase");
                    CheckLayout(unlock.Root, unlock.ConfirmButton, unlock.CancelButton);
                    screenshots.Capture(unlock.Root, "exchange-import-password-en-light.png", SmokeScreenshots.Kind.Settings);
                    unlock.SecretBox.Password = "synthetic unlock";
                    unlock.DialogResult = false;
                }) && unlock.TakePassphrase() is null, "Cancelled import does not return a passphrase");
            }
            using (var unlock = new ExchangePasswordDialog(exporting: false) { Owner = owner })
            {
                Require(Modal(unlock, () =>
                {
                    unlock.SecretBox.Password = "fake unlock";
                    Require(unlock.ConfirmButton.IsEnabled, "Unlock enabled after entering passphrase");
                    Click(unlock.ConfirmButton);
                }), "Unlock accepts nonempty input");
                using var phrase = unlock.TakePassphrase();
                Require(phrase is { Length: 11 }, "Unlock securely returns its submitted passphrase");
            }

            SetLook(LanguagePreference.SimplifiedChinese, true);
            var existingA = new ConnectionProfile(Guid.NewGuid(), "Laboratory", "lab.example");
            var existingB = new ConnectionProfile(Guid.NewGuid(), "Research desktop", "research.example");
            var existing = Catalogue.Empty.WithConnection(existingA).WithConnection(existingB);
            var incoming = Catalogue.Empty
                .WithConnection(new ConnectionProfile(Guid.NewGuid(), existingA.Name, "other.example"))
                .WithConnection(new ConnectionProfile(Guid.NewGuid(), existingB.Name, "remote.example"))
                .WithConnection(new ConnectionProfile(Guid.NewGuid(), "New machine", "new.example"));
            using var doc = ConnectionExchange.Read(ConnectionExchange.Write(incoming, incoming.Connections));
            var plan = new ImportPlan(new ShellViewModel(), existing, doc);
            Require(plan.Conflicts.Count == 2, "Only conflicts are listed");
            var conflict = new ImportConflictsDialog(plan) { Owner = owner, Width = 520 };
            Require(Modal(conflict, () =>
            {
                var edits = Children<TextBox>(conflict.Conflicts).ToArray();
                var skips = Children<CheckBox>(conflict.Conflicts).ToArray();
                Require(edits.Length == 2 && skips.Length == 2 &&
                    edits.Select(e => e.Text).SequenceEqual(plan.Conflicts.Select(c => c.SuggestedName)) &&
                    conflict.ConfirmButton.IsEnabled, "Each conflicting connection has a unique suggested name");
                CheckLayout(conflict.Root, conflict.ConfirmButton, conflict.CancelButton);
                Require(edits.All(e => e.Focusable && e.ActualWidth >= 90) &&
                    skips.All(s => s.Focusable && s.ActualWidth >= 50), "Conflict rows remain usable at minimum width");
                Edit(edits[0], "New machine");
                Require(!conflict.ConfirmButton.IsEnabled, "Conflicts cannot overwrite a non-conflicting incoming name");
                Edit(edits[0], "Unique edited name");
                Edit(edits[1], "unique edited NAME");
                Require(!conflict.ConfirmButton.IsEnabled, "Conflicts cannot resolve to each other's names");
                skips[1].SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
                skips[1].GetBindingExpression(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)!.UpdateSource();
                Sync(conflict.Root);
                Require(!edits[1].IsEnabled && conflict.ConfirmButton.IsEnabled,
                    "Skipping a conflicting row excludes it from name validation");
                screenshots.Capture(conflict.Root, "exchange-import-conflicts-zh-dark.png", SmokeScreenshots.Kind.Settings);
                Click(conflict.ConfirmButton);
            }), "Confirm conflict-only choices");
            Require(conflict.Resolutions.Count == 2 &&
                conflict.Resolutions[plan.Conflicts[0].Index] == "Unique edited name" &&
                conflict.Resolutions[plan.Conflicts[1].Index] is null,
                "Conflict dialog returns edited names and explicit skip choices only");
            var cancel = new ImportConflictsDialog(plan) { Owner = owner };
            Require(!Modal(cancel, () => cancel.DialogResult = false) && cancel.Resolutions.Count == 0,
                "Cancel returns no conflict resolutions");
        }
        finally
        {
            SetLook(beforeLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? LanguagePreference.SimplifiedChinese : LanguagePreference.English, beforeDark);
        }
        Console.WriteLine("Exchange dialogs: actual WPF plain/encrypted export, unlock and conflict-only forms; validation, cancel, localization and compact geometry passed.");
    }

    private static bool Modal(Window window, Action inspect)
    {
        Exception? failure = null;
        window.Dispatcher.BeginInvoke(new Action(() =>
        {
            try { inspect(); }
            catch (Exception ex) { failure = ex; window.DialogResult = false; }
        }), DispatcherPriority.ContextIdle);
        var result = window.ShowDialog();
        if (failure is not null) throw new InvalidOperationException("Exchange dialog verification failed", failure);
        return result == true;
    }

    private static void Edit(TextBox box, string text)
    {
        box.SetCurrentValue(TextBox.TextProperty, text);
        box.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

    private static void Sync(FrameworkElement root)
    {
        root.UpdateLayout();
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        root.UpdateLayout();
    }

    private static void CheckLayout(FrameworkElement root, Button confirm, Button cancel)
    {
        Sync(root);
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), root), element.RenderSize);
        var a = Bounds(confirm);
        var b = Bounds(cancel);
        Require(a.Width >= 80 && b.Width >= 60 &&
            a.Right <= root.ActualWidth && b.Left >= 0 &&
            a.Bottom <= root.ActualHeight && b.Right < a.Left && confirm.Focusable && cancel.Focusable,
            "Modal action buttons remain visible, accessible and non-overlapping");
    }

    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
