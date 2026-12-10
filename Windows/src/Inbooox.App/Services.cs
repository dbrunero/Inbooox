using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inbooox.Core;

namespace Inbooox.App;

public static class Paths
{
    /// <summary>Dati dell'app: database, cache, account demo. Si può spostare con la variabile INBOOOX_HOME.</summary>
    public static string Roaming
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("INBOOOX_HOME");
            var p = string.IsNullOrEmpty(custom)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Inbooox")
                : custom;
            Directory.CreateDirectory(p);
            return p;
        }
    }

    /// <summary>File che non serve sincronizzare: registro errori, profilo di WebView2, allegati aperti.</summary>
    public static string Local
    {
        get
        {
            var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Inbooox");
            Directory.CreateDirectory(p);
            return p;
        }
    }
}

/// <summary>Password e token cifrati con DPAPI: leggibili solo dal tuo utente Windows, su questo PC.</summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private readonly string _file = Path.Combine(Paths.Roaming, "secrets.dat");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Inbooox.secrets.v1");
    private readonly object _lock = new();

    private Dictionary<string, string> Load()
    {
        try
        {
            if (!File.Exists(_file)) return [];
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(_file), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? [];
        }
        catch (Exception e) { Log.Write(e); return []; }
    }

    private void Save(Dictionary<string, string> values)
    {
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(values), Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_file, data);
    }

    public string? Get(string key) { lock (_lock) return Load().GetValueOrDefault(key); }

    public void Set(string key, string value)
    {
        lock (_lock)
        {
            var v = Load();
            if (string.IsNullOrEmpty(value)) v.Remove(key); else v[key] = value;
            Save(v);
        }
    }

    public void Remove(string key) { lock (_lock) { var v = Load(); if (v.Remove(key)) Save(v); } }
}

/// <summary>Preferenze dell'utente, in %APPDATA%\Inbooox\settings.json.</summary>
public sealed class AppSettings
{
    public string AccentHex { get; set; } = Theme.DefaultAccentHex;
    public bool BlockRemoteImages { get; set; } = true;
    public bool AlwaysReadReceipt { get; set; }
    public bool AlwaysDeliveryReceipt { get; set; }
    public MailPriority DefaultPriority { get; set; } = MailPriority.Normal;
    public bool DefaultsApplyToReplies { get; set; } = true;
    public string BackupRoot { get; set; } = "";
    public List<string> ArchiveRoots { get; set; } = [];
    public string AutoBackupInterval { get; set; } = "off";
    public int AutoBackupKeep { get; set; } = 10;
    public DateTime LastAutoBackup { get; set; } = DateTime.MinValue;
    public List<string> HandledReceipts { get; set; } = [];

    private static string FilePath => Path.Combine(Paths.Roaming, "settings.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new(); }
        catch (Exception e) { Log.Write(e); }
        return new AppSettings();
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options)); } catch (Exception e) { Log.Write(e); }
    }
}

/// <summary>Notifiche di Windows (toast) per un'app installata senza pacchetto: l'identità dell'app si registra nel registro dell'utente.</summary>
public static class Toast
{
    private const string AppId = "Inbooox.Mail";
    private static bool _registered;

    public static void Show(string title, string body)
    {
        try
        {
            if (!_registered)
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId);
                key.SetValue("DisplayName", "Inbooox");
                var icon = System.IO.Path.Combine(AppContext.BaseDirectory, "Inbooox.ico");
                if (System.IO.File.Exists(icon)) key.SetValue("IconUri", icon);
                _registered = true;
            }
            static string Esc(string t) => System.Security.SecurityElement.Escape(t) ?? "";
            var xml = new Windows.Data.Xml.Dom.XmlDocument();
            xml.LoadXml($"<toast><visual><binding template=\"ToastGeneric\"><text>{Esc(title)}</text><text>{Esc(body)}</text></binding></visual></toast>");
            Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(AppId).Show(new Windows.UI.Notifications.ToastNotification(xml));
        }
        catch (Exception e) { Log.Write(e); }
    }
}
