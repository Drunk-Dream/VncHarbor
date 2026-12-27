using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using VncHarbor.App.Localization;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Collects an independent encryption passphrase without exposing a managed plaintext copy.</summary>
internal partial class ExchangePasswordDialog : Window, IDisposable
{
    private readonly bool exporting;
    private SecureString? accepted;

    internal ExchangePasswordDialog(bool exporting)
    {
        InitializeComponent();
        NativeWindowTheme.Attach(this);
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
        this.exporting = exporting;
        SecretBox.MaxLength = ConfirmationBox.MaxLength = ConnectionExchange.MaximumPassphraseLength;
        IncludePasswords.Checked += (_, _) => { Refresh(); SecretBox.Focus(); };
        IncludePasswords.Unchecked += (_, _) => { SecretBox.Clear(); ConfirmationBox.Clear(); Refresh(); };
        SecretBox.PasswordChanged += (_, _) => Validate();
        ConfirmationBox.PasswordChanged += (_, _) => Validate();
        Loc.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) =>
        {
            Loc.LanguageChanged -= OnLanguageChanged;
            SecretBox.Clear();
            ConfirmationBox.Clear();
        };
        Loaded += (_, _) => { if (exporting) IncludePasswords.Focus(); else SecretBox.Focus(); };
        Refresh();
    }

    private bool NeedsPassphrase => !exporting || IncludePasswords.IsChecked == true;

    private void OnLanguageChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        Title = Loc.Get(exporting ? "Exchange_ExportTitle" : "Exchange_ImportPasswordTitle");
        ConfirmButton.Content = Loc.Get(exporting ? "Exchange_Export" : "Exchange_Unlock");
        PasswordHint.Text = Loc.Get(exporting ? "Exchange_EncryptedHint" : "Exchange_ImportPasswordHint");
        IncludePasswords.Visibility = exporting ? Visibility.Visible : Visibility.Collapsed;
        PlainWarning.Visibility = NeedsPassphrase ? Visibility.Collapsed : Visibility.Visible;
        PasswordFields.Visibility = NeedsPassphrase ? Visibility.Visible : Visibility.Collapsed;
        ConfirmationFields.Visibility = exporting ? Visibility.Visible : Visibility.Collapsed;
        Validate();
    }

    private bool Validate()
    {
        Feedback.Text = "";
        if (!NeedsPassphrase) return ConfirmButton.IsEnabled = true;
        using var password = SecretBox.SecurePassword;
        if (password.Length < (exporting ? ConnectionExchange.MinimumPassphraseLength : 1))
        {
            if (exporting && password.Length != 0)
                Feedback.Text = Loc.Get("Exchange_PassphraseTooShort");
            return ConfirmButton.IsEnabled = false;
        }

        if (exporting)
        {
            using var confirmation = ConfirmationBox.SecurePassword;
            if (!Equal(password, confirmation))
            {
                if (confirmation.Length > 0) Feedback.Text = Loc.Get("Exchange_PassphraseMismatch");
                return ConfirmButton.IsEnabled = false;
            }
        }
        return ConfirmButton.IsEnabled = true;
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        if (!Validate()) return;
        if (NeedsPassphrase)
        {
            accepted?.Dispose();
            accepted = SecretBox.SecurePassword;
            accepted.MakeReadOnly();
        }
        DialogResult = true;
    }

    /// <summary>Transfers ownership to the caller, which must dispose the returned passphrase.</summary>
    internal SecureString? TakePassphrase()
    {
        var value = accepted;
        accepted = null;
        return value;
    }

    public void Dispose()
    {
        accepted?.Dispose();
        accepted = null;
        SecretBox.Clear();
        ConfirmationBox.Clear();
    }

    private static bool Equal(SecureString left, SecureString right)
    {
        if (left.Length != right.Length) return false;
        IntPtr a = IntPtr.Zero, b = IntPtr.Zero;
        try
        {
            a = Marshal.SecureStringToGlobalAllocUnicode(left);
            b = Marshal.SecureStringToGlobalAllocUnicode(right);
            int difference = 0;
            for (var i = 0; i < left.Length; i++)
                difference |= Marshal.ReadInt16(a, i * 2) ^ Marshal.ReadInt16(b, i * 2);
            return difference == 0;
        }
        finally
        {
            if (a != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(a);
            if (b != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(b);
        }
    }
}
