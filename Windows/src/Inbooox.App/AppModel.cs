using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using Inbooox.Core;

namespace Inbooox.App;

public enum Module { Mail, Calendar, Contacts, Archive }
public enum FocusFilter { All, Primary, Other }
public enum ReplyKind { Reply, ReplyAll, Forward }

public sealed record OpenedMessage(MailSummary Summary, ParsedMessage Parsed);

public sealed class ComposeDraft
{
    public string AccountId { get; set; } = "";
    public string To { get; set; } = "";
    public string Cc { get; set; } = "";
    public string Bcc { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public string InReplyTo { get; set; } = "";
    public string References { get; set; } = "";
    public List<OutgoingAttachment> Attachments { get; } = [];
    public string? ReplyingToId { get; set; }
    public MailPriority Priority { get; set; } = MailPriority.Normal;
    public bool ReadReceipt { get; set; }
    public bool DeliveryReceipt { get; set; }
    /// <summary>Firma scelta per questo messaggio (null = nessuna).</summary>
    public string? SignatureId { get; set; }
    /// <summary>Il blocco di firma esattamente come è stato inserito nel testo, per poterlo sostituire.</summary>
    public string InsertedSignature { get; set; } = "";
    /// <summary>Il testo citato (risposta o inoltro): la firma va subito prima.</summary>
    public string Quote { get; set; } = "";
    /// <summary>Messaggio in HTML: il testo è codice HTML, con le immagini sostituite da segnaposto (vedi Images).</summary>
    public bool IsHtml { get; set; }
    /// <summary>Le immagini del messaggio HTML: segnaposto → data:.</summary>
    public Dictionary<string, string> Images { get; set; } = [];
    /// <summary>Il codice HTML completo, con le immagini.</summary>
    public string ExpandedHtml => HtmlMail.ExpandImages(Body, Images);
}

public sealed record Banner(string Text, bool IsError);

/// <summary>Stato dell'app e operazioni: è la versione Windows del modello della app per Mac.</summary>
public sealed class AppModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<Banner>? BannerShown;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public MailStore Store { get; }
    public AppSettings Settings { get; }
    public ISecretStore Secrets { get; } = new DpapiSecretStore();

    public List<Account> Accounts { get; private set; } = [];
    public List<Folder> Folders { get; private set; } = [];
    public List<MailSummary> Messages { get; private set; } = [];
    public List<CalendarEvent> Events { get; private set; } = [];
    public List<Contact> Contacts { get; private set; } = [];
    public List<MailSpace> Spaces { get; private set; } = [];
    public Dictionary<string, int> SpaceCounts { get; private set; } = [];
    public List<MailRule> Rules { get; private set; } = [];
    public List<MailSignature> Signatures { get; private set; } = [];
    /// <summary>Messaggi inviati con richiesta di ricevuta, con le ricevute arrivate.</summary>
    public List<TrackedMessage> Tracked { get; private set; } = [];
    private string? _trackedSelection;
    public string? TrackedSelection { get => _trackedSelection; set { _trackedSelection = value; Changed(); } }
    public Dictionary<string, string> DefaultSignatureIds { get; private set; } = [];
    public HashSet<string> Syncing { get; } = [];

    private Module _module = Module.Mail;
    public Module Module { get => _module; set { if (_module == value) return; _module = value; Changed(); } }

    /// <summary>"u:inbox", "u:flagged", "u:unread", "u:trash", "f:&lt;cartella&gt;", "s:&lt;spazio&gt;".</summary>
    private string _selection = "u:inbox";
    public string Selection { get => _selection; set { if (_selection == value) return; _selection = value; Changed(); SelectionChanged(); } }

    private HashSet<string> _selectedIds = [];
    public HashSet<string> SelectedIds
    {
        get => _selectedIds;
        set { if (_selectedIds.SetEquals(value)) return; _selectedIds = value; Changed(); OpenSelection(); }
    }

    private string _searchText = "";
    public string SearchText { get => _searchText; set { if (_searchText == value) return; _searchText = value; ReloadMessages(); } }

    private FocusFilter _focus = FocusFilter.All;
    public FocusFilter Focus { get => _focus; set { if (_focus == value) return; _focus = value; Changed(); ReloadMessages(); } }

    private OpenedMessage? _opened;
    public OpenedMessage? Opened { get => _opened; private set { _opened = value; Changed(); } }

    private bool _isLoadingMessage;
    public bool IsLoadingMessage { get => _isLoadingMessage; private set { _isLoadingMessage = value; Changed(); } }

    private readonly Dictionary<string, IMailProvider> _providers = [];
    private readonly Dictionary<string, int> _limits = [];
    private CancellationTokenSource? _openCts;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(5) };

    public AppModel()
    {
        Settings = AppSettings.Load();
        Store = new MailStore(Paths.Roaming);
        Tracked = Store.TrackedMessages();
        if (Settings.BackupRoot.Length == 0) Settings.BackupRoot = Path.Combine(Paths.Roaming, "Backups");
        if (!Settings.ArchiveRoots.Contains(Settings.BackupRoot)) Settings.ArchiveRoots.Insert(0, Settings.BackupRoot);
        Accounts = Store.Accounts();
        Folders = Store.Folders();
        Events = Store.Events();
        Contacts = Store.Contacts();
        Spaces = Store.Spaces();
        SpaceCounts = Store.SpaceCounts();
        Rules = Store.Rules();
        ReloadSignatures();
        ReloadMessages();
    }

    /// <summary>Avvia la sincronizzazione periodica (ogni 5 minuti) e i backup automatici.</summary>
    public void Start()
    {
        ReloadSnapshots();
        _timer.Tick += async (_, _) => { MaybeAutoBackup(); await SyncAllAsync(); };
        _timer.Start();
        _ = SyncAllAsync();
        MaybeAutoBackup();
    }

    // MARK: Messaggi a schermo

    public void Say(string text, bool error = false) => BannerShown?.Invoke(new Banner(text, error));

    public void Report(Exception e)
    {
        if (e is OperationCanceledException) return;
        Log.Write(e);
        Say(e.Message, error: true);
    }

    // MARK: Account

    public Account? Account(string id) => Accounts.FirstOrDefault(a => a.Id == id);
    public Folder? Folder(string id) => Folders.FirstOrDefault(f => f.Id == id);
    public List<Folder> FoldersOf(string accountId) => Folders.Where(f => f.AccountId == accountId).ToList();

    public IMailProvider Provider(Account account)
    {
        if (_providers.TryGetValue(account.Id, out var p)) return p;
        var id = account.Id;
        p = account.Kind switch
        {
            AccountKind.Imap => new ImapProvider(account, () => Secrets.Get(SecretKeys.Password(id))),
            AccountKind.Gmail => new GmailProvider(account, () => (Secrets.Get(SecretKeys.GmailRefresh(id)), Secrets.Get(SecretKeys.GmailSecret(id)))),
            _ => new DemoProvider(account, Path.Combine(Paths.Roaming, $"demo-{id}.json")),
        };
        _providers[id] = p;
        return p;
    }

    private void DropProvider(string id)
    {
        if (_providers.Remove(id, out var p) && p is IDisposable d) d.Dispose();
    }

    public void Save(Account account)
    {
        Store.Save(account);
        DropProvider(account.Id);
        Accounts = Store.Accounts();
        Changed(nameof(Accounts));
        _ = SyncAsync(account);
    }

    public void Remove(Account account)
    {
        Store.DeleteAccount(account.Id);
        foreach (var key in new[] { SecretKeys.Password(account.Id), SecretKeys.GmailRefresh(account.Id), SecretKeys.GmailSecret(account.Id) }) Secrets.Remove(key);
        try { File.Delete(Path.Combine(Paths.Roaming, $"demo-{account.Id}.json")); } catch { }
        DropProvider(account.Id);
        Accounts = Store.Accounts();
        Folders = Store.Folders();
        ReloadSignatures();
        Changed(nameof(Accounts));
        Changed(nameof(Folders));
        Selection = "u:inbox";
        ReloadMessages();
    }

    public void AddDemoAccount()
    {
        var n = Accounts.Count(a => a.Kind == AccountKind.Demo);
        Save(new Account { Kind = AccountKind.Demo, Name = n == 0 ? "Demo" : $"Demo {n + 1}", Email = "demo@inbooox.example",
                           DisplayName = "Utente Demo", ColorIndex = Accounts.Count });
    }

    // MARK: Sincronizzazione

    public async Task SyncAllAsync()
    {
        foreach (var account in Accounts.ToList()) await SyncAsync(account);
    }

    public async Task SyncAsync(Account account)
    {
        if (!Syncing.Add(account.Id)) return;
        Changed(nameof(Syncing));
        try
        {
            var listed = await Provider(account).ListFoldersAsync();
            Store.ReplaceFolders(account.Id, listed);
            Folders = Store.Folders();
            Changed(nameof(Folders));
            foreach (var f in listed.Where(f => f.Role == FolderRole.Inbox || Selection == "f:" + f.Id)) await SyncFolderAsync(f);
        }
        catch (Exception e) { Report(new MailException($"{account.Name}: {e.Message}")); }
        finally { Syncing.Remove(account.Id); Changed(nameof(Syncing)); }
    }

    public async Task SyncFolderAsync(Folder folder)
    {
        if (Account(folder.AccountId) is not { } account) return;
        var known = Store.Messages(folder.Id).Select(m => m.Id).ToHashSet();
        var fetched = await Provider(account).FetchSummariesAsync(folder, new FetchQuery(Limit: _limits.GetValueOrDefault(folder.Id, 150)));
        Store.ReplaceMessages(folder.Id, fetched);
        var fresh = fetched.Where(m => !known.Contains(m.Id)).ToList();
        Store.Harvest(fresh.Where(m => !m.IsBulk).Select(m => m.From));
        Contacts = Store.Contacts();
        Changed(nameof(Contacts));
        // Le regole valgono per la posta che arriva, non per quella già presente al primo collegamento.
        if (folder.Role == FolderRole.Inbox && known.Count > 0) await ApplyRulesAsync(fresh, folder, account);
        if (folder.Role == FolderRole.Inbox) await CheckReceiptsAsync(folder, account);
        ReloadMessages();
    }

    // MARK: Ricevute dei messaggi inviati

    public TrackedMessage? Tracking(string messageId)
    {
        var id = ReceiptParser.Normalize(messageId);
        return id.Length == 0 ? null : Tracked.FirstOrDefault(t => t.Id == id);
    }

    private void ReloadTracked() { Tracked = Store.TrackedMessages(); Changed(nameof(Tracked)); }

    /// <summary>Cerca tra la posta in arrivo le ricevute dei messaggi tracciati e le collega a loro.</summary>
    private async Task CheckReceiptsAsync(Folder folder, Account account)
    {
        if (Tracked.Count == 0) return;
        var since = Tracked.Min(t => t.SentAt).AddHours(-1);
        var candidates = Store.Messages(folder.Id).Where(m => m.Date >= since && ReceiptParser.MightBeReceipt(m.Subject, m.From.Email + " " + m.From.Name)
                                                              && !Store.IsReceiptSourceChecked(m.Id)).Take(40).ToList();
        if (candidates.Count == 0) return;
        var news = new List<ReceiptReport>();
        foreach (var m in candidates)
        {
            byte[] raw;
            try { raw = Store.CachedRaw(m.Id) ?? await Provider(account).FetchRawAsync(folder, m.RemoteId); }
            catch (Exception e) { Log.Write(e); continue; }
            Store.MarkReceiptSourceChecked(m.Id);
            news.AddRange(ReceiptParser.Parse(raw).Where(Store.Record));
        }
        if (news.Count == 0) return;
        ReloadTracked();
        foreach (var r in news) Notify(r);
    }

    private void Notify(ReceiptReport r)
    {
        if (Tracked.FirstOrDefault(t => t.Id == r.OriginalMessageId) is not { } m) return;
        var name = Contacts.FirstOrDefault(c => c.Email.Equals(r.Recipient, StringComparison.OrdinalIgnoreCase))?.Name ?? "";
        var who = name.Length > 0 ? name : r.Recipient;
        var text = r.Kind switch
        {
            ReceiptKind.Read => $"{who} ha letto «{m.Subject}»",
            ReceiptKind.Delivered => $"«{m.Subject}» è stato consegnato a {who}",
            ReceiptKind.Delayed => $"La consegna di «{m.Subject}» a {who} è in ritardo",
            ReceiptKind.Failed => $"«{m.Subject}» non è stato consegnato a {who}",
            _ => $"{who} ha eliminato «{m.Subject}» senza leggerlo",
        };
        Say(text, r.Kind == ReceiptKind.Failed);
        Toast.Show(r.Kind == ReceiptKind.Read ? "Messaggio letto" : "Ricevuta di consegna", text);
    }

    public void ForgetTracking(string id)
    {
        Store.DeleteTracked(id);
        if (TrackedSelection == id) TrackedSelection = null;
        ReloadTracked();
    }

    public void Refresh() => _ = RefreshAsync();

    private async Task RefreshAsync()
    {
        await SyncAllAsync();
        if (Selection.StartsWith("f:") && Folder(Selection[2..]) is { } f) { try { await SyncFolderAsync(f); } catch (Exception e) { Report(e); } }
    }

    public bool CanLoadMore => Selection.StartsWith("f:") && SearchText.Length == 0 && Messages.Count >= _limits.GetValueOrDefault(Selection[2..], 150);

    public void LoadMore()
    {
        if (!Selection.StartsWith("f:") || Folder(Selection[2..]) is not { } f) return;
        _limits[f.Id] = _limits.GetValueOrDefault(f.Id, 150) + 200;
        _ = SafeAsync(() => SyncFolderAsync(f));
    }

    private async Task SafeAsync(Func<Task> work)
    {
        try { await work(); } catch (Exception e) { Report(e); }
    }

    private async Task ApplyRulesAsync(List<MailSummary> fresh, Folder folder, Account account)
    {
        if (Rules.Count == 0) return;
        var provider = Provider(account);
        foreach (var m in fresh)
        {
            var rule = Rules.FirstOrDefault(r => r.Matches(m));
            if (rule is null) continue;
            try
            {
                switch (rule.Action)
                {
                    case RuleAction.Move:
                        var target = FoldersOf(account.Id).FirstOrDefault(f => f.Path == rule.FolderPath || f.Name == rule.FolderPath);
                        if (target is null || target.Id == folder.Id) continue;
                        await provider.MoveAsync(folder, [m.RemoteId], target);
                        Store.DeleteMessages([m.Id]);
                        if (m.IsUnread) Store.AdjustUnread(folder.Id, -1);
                        break;
                    case RuleAction.Space:
                        if (Spaces.All(s => s.Id != rule.SpaceId)) continue;
                        var raw = await provider.FetchRawAsync(folder, m.RemoteId);
                        Store.Cache(raw, m.Id);
                        Store.AddToSpace(rule.SpaceId, raw);
                        break;
                    case RuleAction.MarkRead:
                        await provider.SetFlagsAsync(folder, [m.RemoteId], MailFlags.Seen, MailFlags.None);
                        if (m.IsUnread) { Store.UpdateFlags(m.Id, m.Flags | MailFlags.Seen); Store.AdjustUnread(folder.Id, -1); }
                        break;
                    case RuleAction.Flag:
                        await provider.SetFlagsAsync(folder, [m.RemoteId], MailFlags.Flagged, MailFlags.None);
                        Store.UpdateFlags(m.Id, m.Flags | MailFlags.Flagged);
                        break;
                }
            }
            catch (Exception e) { Report(new MailException($"Regola non applicata a \"{m.Subject}\": {e.Message}")); }
        }
        Folders = Store.Folders();
        SpaceCounts = Store.SpaceCounts();
        Changed(nameof(Folders));
        Changed(nameof(SpaceCounts));
    }

    public void Save(MailRule rule) { Store.Save(rule); Rules = Store.Rules(); Changed(nameof(Rules)); }
    public void Delete(MailRule rule) { Store.DeleteRule(rule.Id); Rules = Store.Rules(); Changed(nameof(Rules)); }

    // MARK: Cartelle e spazi

    public void CreateFolder(string name, Account account) => _ = SafeAsync(async () =>
    {
        await Provider(account).CreateFolderAsync(name.Trim());
        await SyncAsync(account);
        Say($"Cartella \"{name.Trim()}\" creata.");
    });

    public void Save(MailSpace space) { Store.Save(space); Spaces = Store.Spaces(); Changed(nameof(Spaces)); }

    public void Delete(MailSpace space)
    {
        Store.DeleteSpace(space.Id);
        Spaces = Store.Spaces();
        SpaceCounts = Store.SpaceCounts();
        Changed(nameof(Spaces));
        if (Selection == "s:" + space.Id) Selection = "u:inbox";
    }

    public void AddToSpace(IReadOnlySet<string> ids, MailSpace space) => _ = SafeAsync(async () =>
    {
        var added = 0;
        foreach (var m in Messages.Where(m => ids.Contains(m.Id)).ToList())
        {
            var raw = await RawAsync(m);
            if (raw is not null && Store.AddToSpace(space.Id, raw)) added++;
        }
        SpaceCounts = Store.SpaceCounts();
        Changed(nameof(SpaceCounts));
        Say(added == 0 ? $"Già presenti nello spazio \"{space.Name}\"." : $"{(added == 1 ? "1 messaggio salvato" : $"{added} messaggi salvati")} nello spazio \"{space.Name}\".");
        if (Selection == "s:" + space.Id) ReloadMessages();
    });

    private async Task<byte[]?> RawAsync(MailSummary m, CancellationToken ct = default)
    {
        if (m.AccountId == "space") return Store.SpaceRaw(m.RemoteId);
        if (Store.CachedRaw(m.Id) is { } cached) return cached;
        if (Account(m.AccountId) is not { } account || Folder(m.FolderId) is not { } folder) return null;
        var raw = await Provider(account).FetchRawAsync(folder, m.RemoteId, ct);
        Store.Cache(raw, m.Id);
        return raw;
    }

    // MARK: Lista messaggi

    public bool ShowsFocusFilter => Selection == "u:inbox" || (Selection.StartsWith("f:") && Folder(Selection[2..])?.Role == FolderRole.Inbox);

    public bool IsTrashSelected => Selection == "u:trash" || (Selection.StartsWith("f:") && Folder(Selection[2..])?.Role == FolderRole.Trash);

    public bool IsSpaceSelected => Selection.StartsWith("s:");

    public string ListTitle => SearchText.Length > 0 ? "Risultati" : Selection switch
    {
        "u:inbox" => "Posta in arrivo",
        "u:flagged" => "Contrassegnati",
        "u:unread" => "Non letti",
        "u:trash" => "Cestino",
        "u:tracked" => "Tracciati",
        _ when Selection.StartsWith("f:") => Folder(Selection[2..])?.Name ?? "Cartella",
        _ when Selection.StartsWith("s:") => Spaces.FirstOrDefault(s => s.Id == Selection[2..])?.Name ?? "Spazio",
        _ => "Posta",
    };

    private void SelectionChanged()
    {
        _selectedIds = [];
        _focus = FocusFilter.All;
        Changed(nameof(SelectedIds));
        Changed(nameof(Focus));
        Opened = null;
        ReloadMessages();
        if (Selection.StartsWith("f:") && Folder(Selection[2..]) is { } f) _ = SafeAsync(() => SyncFolderAsync(f));
        if (Selection == "u:trash")
            foreach (var t in Folders.Where(f => f.Role == FolderRole.Trash).ToList()) _ = SafeAsync(() => SyncFolderAsync(t));
    }

    public void ReloadMessages()
    {
        var query = SearchText.Trim();
        List<MailSummary> list;
        if (Selection.StartsWith("s:")) list = Store.SpaceMessages(Selection[2..], query);
        else if (query.Length > 0) list = Store.Search(query, Selection.StartsWith("f:") ? Selection[2..] : null);
        else list = Selection switch
        {
            "u:inbox" => Store.Messages(FolderRole.Inbox),
            "u:flagged" => Store.Messages(MailFlags.Flagged, true),
            "u:unread" => Store.Messages(MailFlags.Seen, false),
            "u:trash" => Store.Messages(FolderRole.Trash),
            "u:tracked" => [],
            _ when Selection.StartsWith("f:") => Store.Messages(Selection[2..]),
            _ => [],
        };
        if (ShowsFocusFilter && query.Length == 0)
        {
            if (Focus == FocusFilter.Primary) list.RemoveAll(m => m.IsBulk);
            if (Focus == FocusFilter.Other) list.RemoveAll(m => !m.IsBulk);
        }
        Messages = list;
        var visible = list.Select(m => m.Id).ToHashSet();
        if (!_selectedIds.IsSubsetOf(visible)) { _selectedIds.IntersectWith(visible); Changed(nameof(SelectedIds)); }
        Changed(nameof(Messages));
    }

    // MARK: Lettura

    private void OpenSelection()
    {
        _openCts?.Cancel();
        if (_selectedIds.Count != 1 || Messages.FirstOrDefault(m => m.Id == _selectedIds.First()) is not { } summary)
        {
            Opened = null;
            IsLoadingMessage = false;
            return;
        }
        if (Opened?.Summary.Id == summary.Id) return;
        Opened = null;
        _openCts = new CancellationTokenSource();
        _ = OpenAsync(summary, _openCts.Token);
    }

    private async Task OpenAsync(MailSummary summary, CancellationToken ct)
    {
        IsLoadingMessage = true;
        try
        {
            var raw = await RawAsync(summary, ct) ?? throw new MailException("La copia di questo messaggio non è più disponibile.");
            var parsed = await Task.Run(() => new ParsedMessage(raw), ct);
            if (ct.IsCancellationRequested) return;
            if (summary.AccountId != "space") Store.SetBody(summary.Id, parsed.Snippet, parsed.PlainText, parsed.HasRealAttachments);
            Opened = new OpenedMessage(summary, parsed);
            if (summary.IsUnread) SetFlag(MailFlags.Seen, true, new HashSet<string> { summary.Id });
        }
        catch (Exception e) { if (!ct.IsCancellationRequested) Report(e); }
        finally { if (!ct.IsCancellationRequested) IsLoadingMessage = false; }
    }

    // MARK: Azioni sui messaggi

    private sealed record Group(Account Account, Folder Folder, List<MailSummary> Messages);

    private List<Group> Groups(IReadOnlySet<string> ids)
    {
        var groups = new Dictionary<string, Group>();
        foreach (var m in Messages.Where(m => ids.Contains(m.Id)))
        {
            if (Account(m.AccountId) is not { } a || Folder(m.FolderId) is not { } f) continue;
            if (!groups.TryGetValue(f.Id, out var g)) groups[f.Id] = g = new Group(a, f, []);
            g.Messages.Add(m);
        }
        return groups.Values.ToList();
    }

    public void SetFlag(MailFlags flag, bool on, IReadOnlySet<string> ids)
    {
        if (Selection.StartsWith("s:"))
            foreach (var m in Messages.Where(m => ids.Contains(m.Id)))
                Store.SetSpaceFlags(Selection[2..], m.RemoteId, on ? m.Flags | flag : m.Flags & ~flag);
        foreach (var g in Groups(ids))
        {
            var changed = g.Messages.Where(m => m.Flags.HasFlag(flag) != on).ToList();
            if (changed.Count == 0) continue;
            foreach (var m in changed) Store.UpdateFlags(m.Id, on ? m.Flags | flag : m.Flags & ~flag);
            if (flag == MailFlags.Seen) Store.AdjustUnread(g.Folder.Id, on ? -changed.Count : changed.Count);
            var provider = Provider(g.Account);
            _ = SafeAsync(() => provider.SetFlagsAsync(g.Folder, changed.Select(m => m.RemoteId).ToList(), on ? flag : MailFlags.None, on ? MailFlags.None : flag));
        }
        Folders = Store.Folders();
        Changed(nameof(Folders));
        ReloadMessages();
        if (Opened is { } o && ids.Contains(o.Summary.Id) && Messages.FirstOrDefault(m => m.Id == o.Summary.Id) is { } fresh) Opened = o with { Summary = fresh };
    }

    public void ToggleRead(IReadOnlySet<string> ids) => SetFlag(MailFlags.Seen, Messages.Any(m => ids.Contains(m.Id) && m.IsUnread), ids);

    public void ToggleFlag(IReadOnlySet<string> ids) =>
        SetFlag(MailFlags.Flagged, !Messages.Where(m => ids.Contains(m.Id)).All(m => m.Flags.HasFlag(MailFlags.Flagged)), ids);

    private enum Relocation { Trash, Archive, Move }

    private void Relocate(IReadOnlySet<string> ids, Relocation how, Folder? destination = null)
    {
        if (Selection.StartsWith("s:"))
        {
            // In uno spazio "elimina" toglie solo la copia locale: la posta sul server non viene toccata.
            if (how != Relocation.Trash) { Say("I messaggi di uno spazio sono copie locali: puoi solo rimuoverli dallo spazio.", true); return; }
            Store.RemoveFromSpace(Selection[2..], Messages.Where(m => ids.Contains(m.Id)).Select(m => m.RemoteId));
            SpaceCounts = Store.SpaceCounts();
            Changed(nameof(SpaceCounts));
            SelectedIds = [];
            ReloadMessages();
            return;
        }
        var groups = Groups(ids);
        if (groups.Count == 0) return;
        // Seleziona il messaggio successivo, come ci si aspetta da un programma di posta.
        var last = Messages.FindLastIndex(m => ids.Contains(m.Id));
        if (last >= 0)
        {
            var next = Messages.Skip(last + 1).FirstOrDefault(m => !ids.Contains(m.Id)) ?? Messages.Take(last).LastOrDefault(m => !ids.Contains(m.Id));
            _selectedIds = next is null ? [] : [next.Id];
        }
        foreach (var g in groups)
        {
            Store.DeleteMessages(g.Messages.Select(m => m.Id));
            Store.AdjustUnread(g.Folder.Id, -g.Messages.Count(m => m.IsUnread));
            var provider = Provider(g.Account);
            var remote = g.Messages.Select(m => m.RemoteId).ToList();
            _ = SafeAsync(async () =>
            {
                try
                {
                    switch (how)
                    {
                        case Relocation.Trash: await provider.TrashAsync(g.Folder, remote); break;
                        case Relocation.Archive: await provider.ArchiveAsync(g.Folder, remote); break;
                        default: await provider.MoveAsync(g.Folder, remote, destination!); break;
                    }
                    var dest = how switch
                    {
                        Relocation.Trash => FoldersOf(g.Account.Id).FirstOrDefault(f => f.Role == FolderRole.Trash),
                        Relocation.Archive => FoldersOf(g.Account.Id).FirstOrDefault(f => f.Role == FolderRole.Archive),
                        _ => destination,
                    };
                    if (dest is not null && dest.Id != g.Folder.Id) await SyncFolderAsync(dest);
                    var listed = await provider.ListFoldersAsync();
                    Store.ReplaceFolders(g.Account.Id, listed);
                    Folders = Store.Folders();
                    Changed(nameof(Folders));
                }
                catch
                {
                    await SyncFolderAsync(g.Folder);
                    throw;
                }
            });
        }
        Folders = Store.Folders();
        Changed(nameof(Folders));
        Changed(nameof(SelectedIds));
        ReloadMessages();
        OpenSelection();
    }

    public bool AnyInTrash(IReadOnlySet<string> ids) => Messages.Any(m => ids.Contains(m.Id) && Folder(m.FolderId)?.Role == FolderRole.Trash);

    /// <summary>Fuori dal cestino sposta nel cestino; dentro il cestino chiede conferma ed elimina per sempre.</summary>
    public void Trash(IReadOnlySet<string> ids)
    {
        if (ids.Count == 0) return;
        if (AnyInTrash(ids))
        {
            var n = ids.Count;
            if (!Ui.Confirm(n == 1 ? "Eliminare definitivamente questo messaggio?" : $"Eliminare definitivamente {n} messaggi?",
                            "L'operazione non si può annullare: i messaggi vengono rimossi anche dal server. Se li hai salvati in un backup restano nell'archivio.",
                            "Elimina definitivamente")) return;
            Relocate(ids, Relocation.Trash);
            Say(n == 1 ? "Messaggio eliminato definitivamente." : $"{n} messaggi eliminati definitivamente.");
            return;
        }
        Relocate(ids, Relocation.Trash);
    }

    public void Archive(IReadOnlySet<string> ids) => Relocate(ids, Relocation.Archive);

    public void Move(IReadOnlySet<string> ids, Folder destination)
    {
        if (!Messages.Where(m => ids.Contains(m.Id)).All(m => m.AccountId == destination.AccountId))
        {
            Say("Puoi spostare i messaggi solo tra cartelle dello stesso account.", true);
            return;
        }
        Relocate(ids, Relocation.Move, destination);
    }

    /// <summary>Rimette nella posta in arrivo i messaggi che erano nel cestino.</summary>
    public void RestoreFromTrash(IReadOnlySet<string> ids)
    {
        foreach (var group in Messages.Where(m => ids.Contains(m.Id)).GroupBy(m => m.AccountId).ToList())
            if (FoldersOf(group.Key).FirstOrDefault(f => f.Role == FolderRole.Inbox) is { } inbox)
                Relocate(group.Select(m => m.Id).ToHashSet(), Relocation.Move, inbox);
    }

    /// <summary>Elimina per sempre tutto il contenuto del cestino mostrato.</summary>
    public void EmptyTrash()
    {
        var targets = Folders.Where(f => f.Role == FolderRole.Trash).ToList();
        if (Selection.StartsWith("f:")) targets = targets.Where(f => f.Id == Selection[2..]).ToList();
        _ = SafeAsync(async () =>
        {
            var removed = 0;
            foreach (var trash in targets)
            {
                if (Account(trash.AccountId) is not { } account) continue;
                var provider = Provider(account);
                var refs = await provider.ListRefsAsync(trash, new FetchQuery());
                foreach (var chunk in refs.Select(r => r.RemoteId).Chunked(200))
                {
                    await provider.TrashAsync(trash, chunk);
                    removed += chunk.Count;
                }
                await SyncFolderAsync(trash);
            }
            Folders = Store.Folders();
            Changed(nameof(Folders));
            SelectedIds = [];
            ReloadMessages();
            Say(removed == 0 ? "Il cestino era già vuoto." : $"Cestino svuotato: {removed} messaggi eliminati definitivamente.");
        });
    }

    // MARK: Ricevute di lettura

    private string ReceiptKey(OpenedMessage o) => o.Parsed.MessageId.Length > 0 ? o.Parsed.MessageId : o.Summary.Id;

    public bool PendingReceipt =>
        Opened is { } o && o.Parsed.ReceiptTo is { } target && Account(o.Summary.AccountId) is not null && !Settings.HandledReceipts.Contains(ReceiptKey(o))
        // Mai per i messaggi che hai scritto tu (Inviati, Bozze, o una copia mandata a te stesso).
        && !Accounts.Any(a => a.Email.Equals(target.Email, StringComparison.OrdinalIgnoreCase) || a.Email.Equals(o.Parsed.From.Email, StringComparison.OrdinalIgnoreCase))
        && Folder(o.Summary.FolderId)?.Role is not (FolderRole.Sent or FolderRole.Drafts);

    public void AnswerReceipt(bool send)
    {
        if (Opened is not { } o || Account(o.Summary.AccountId) is not { } account) return;
        Settings.HandledReceipts.Add(ReceiptKey(o));
        if (Settings.HandledReceipts.Count > 2000) Settings.HandledReceipts.RemoveRange(0, Settings.HandledReceipts.Count - 2000);
        Settings.Save();
        Opened = o;
        if (!send || ReadReceipt.Build(o.Parsed, account.Sender) is not { } receipt) return;
        _ = SafeAsync(async () =>
        {
            await Provider(account).SendAsync(receipt.Raw, account.Email, [receipt.Recipient], false);
            Say("Conferma di lettura inviata.");
        });
    }

    // MARK: Firme

    public void ReloadSignatures()
    {
        Signatures = Store.Signatures();
        DefaultSignatureIds = Store.DefaultSignatures();
        Changed(nameof(Signatures));
    }

    public List<MailSignature> SignaturesOf(string accountId) => Signatures.Where(s => s.AccountId == accountId).ToList();

    public MailSignature? DefaultSignature(string accountId) =>
        DefaultSignatureIds.TryGetValue(accountId, out var id) ? Signatures.FirstOrDefault(s => s.Id == id) : null;

    public MailSignature AddSignature(string accountId)
    {
        var n = SignaturesOf(accountId).Count;
        var account = Account(accountId);
        var sig = new MailSignature { AccountId = accountId, Name = n == 0 ? "Firma" : $"Firma {n + 1}",
                                      Text = account is null ? "" : (account.DisplayName.Length > 0 ? account.DisplayName : account.Email) };
        Store.Save(sig);
        // La prima firma di una casella diventa subito la predefinita.
        if (n == 0) Store.SetDefaultSignature(accountId, sig.Id);
        ReloadSignatures();
        return sig;
    }

    public void Save(MailSignature s) { Store.Save(s); ReloadSignatures(); }

    public void Delete(MailSignature s)
    {
        var wasDefault = DefaultSignatureIds.GetValueOrDefault(s.AccountId) == s.Id;
        Store.DeleteSignature(s.Id);
        ReloadSignatures();
        if (wasDefault && SignaturesOf(s.AccountId).FirstOrDefault() is { } next) SetDefaultSignature(s.AccountId, next.Id);
    }

    public void SetDefaultSignature(string accountId, string? signatureId)
    {
        Store.SetDefaultSignature(accountId, signatureId);
        ReloadSignatures();
    }

    /// <summary>Mette nel testo la firma scelta al posto di quella inserita prima (se l'utente non l'ha modificata).</summary>
    public void ApplySignature(string? signatureId, ComposeDraft d)
    {
        var block = SignatureBlock(SignatureById(signatureId), d);
        d.SignatureId = block.Length == 0 ? null : signatureId;
        d.Body = SignatureInsertion.Apply(block, d.InsertedSignature, d.Body, d.Quote);
        d.InsertedSignature = block;
    }

    public MailSignature? SignatureById(string? id) => id is null ? null : Signatures.FirstOrDefault(s => s.Id == id);

    /// <summary>Il blocco di firma nel formato del messaggio; per l'HTML le immagini diventano segnaposto della bozza.</summary>
    private static string SignatureBlock(MailSignature? sig, ComposeDraft d)
    {
        if (sig is null) return "";
        if (!d.IsHtml) return SignatureInsertion.Block(sig.Text);
        var (html, images) = HtmlMail.CollapseImages(sig.HtmlContent);
        foreach (var (k, v) in images) d.Images.TryAdd(k, v);
        return SignatureInsertion.HtmlBlock(html);
    }

    /// <summary>Passa il messaggio da testo semplice a HTML o viceversa, tenendo al suo posto firma e citazione.</summary>
    public void SetHtml(bool on, ComposeDraft d)
    {
        if (d.IsHtml == on) return;
        var sig = SignatureById(d.SignatureId);
        var oldBlock = d.InsertedSignature;
        var quote = d.Quote;
        var body = d.Body;
        d.IsHtml = on;
        if (!on) d.Images = [];
        var newBlock = SignatureBlock(sig, d);
        Func<string, string> transform = on ? HtmlMail.Escape : HtmlMail.ToPlain;
        (d.Body, d.InsertedSignature) = SignatureInsertion.Convert(body, oldBlock, quote, newBlock, transform);
        d.Quote = transform(quote);
    }

    /// <summary>Inserisce un'immagine nel messaggio HTML, prima della firma (o in fondo).</summary>
    public void InsertImage(byte[] data, string mimeType, ComposeDraft d)
    {
        if (data.Length > HtmlMail.MaxImageBytes)
            throw new MailException($"L'immagine è troppo grande ({data.Length / 1024} KB): il massimo è {HtmlMail.MaxImageBytes / 1024} KB.");
        if (!d.IsHtml) SetHtml(true, d);
        var uri = HtmlMail.DataUriOf(data, mimeType);
        var token = HtmlMail.TokenFor(uri);
        d.Images[token] = uri;
        var tag = "\n" + HtmlMail.ImageTag(token) + "\n";
        var at = SignatureInsertion.Locate(d.InsertedSignature, d.Body, d.Quote);
        if (at < 0 && d.Quote.Length > 0) at = d.Body.LastIndexOf(d.Quote, StringComparison.Ordinal);
        d.Body = at >= 0 ? d.Body.Insert(at, tag) : d.Body + tag;
    }

    // MARK: Scrittura

    public string? DefaultAccountId()
    {
        if (Selection.StartsWith("f:") && Folder(Selection[2..]) is { } f) return f.AccountId;
        if (Opened is { } o && Account(o.Summary.AccountId) is not null) return o.Summary.AccountId;
        return Accounts.FirstOrDefault()?.Id;
    }

    private void ApplyDefaults(ComposeDraft d, bool isReply)
    {
        if (!isReply || Settings.DefaultsApplyToReplies)
        {
            d.ReadReceipt = Settings.AlwaysReadReceipt;
            d.DeliveryReceipt = Settings.AlwaysDeliveryReceipt;
            d.Priority = Settings.DefaultPriority;
        }
        ApplySignature(DefaultSignatureIds.GetValueOrDefault(d.AccountId), d);
    }

    public ComposeDraft? NewDraft(string to = "")
    {
        if (DefaultAccountId() is not { } accountId) { Say("Aggiungi prima un account.", true); return null; }
        var d = new ComposeDraft { AccountId = accountId, To = to };
        ApplyDefaults(d, false);
        return d;
    }

    public ComposeDraft? ReplyDraft(ReplyKind kind) =>
        Opened is { } o ? ReplyDraft(kind, o.Parsed, o.Summary.AccountId, o.Summary.Id, o.Summary.Date) : null;

    /// <summary>Risposta o inoltro di un messaggio qualsiasi (anche aperto da un file .eml).</summary>
    public ComposeDraft? ReplyDraft(ReplyKind kind, ParsedMessage p, string? accountId = null, string? summaryId = null, DateTime? fallbackDate = null)
    {
        var guess = Accounts.FirstOrDefault(a => p.To.Concat(p.Cc).Any(t => t.Email.Equals(a.Email, StringComparison.OrdinalIgnoreCase)));
        var account = (accountId is null ? null : Account(accountId)) ?? guess ?? Accounts.FirstOrDefault();
        if (account is null) return null;
        var d = new ComposeDraft { AccountId = account.Id };
        var when = (p.Date ?? fallbackDate ?? DateTime.UtcNow).ToLocalTime().ToString("d MMMM yyyy 'alle' HH:mm", Ui.It);
        var quoted = string.Join("\n", p.PlainText.Replace("\r\n", "\n").Split('\n').Select(l => "> " + l));
        var bare = System.Text.RegularExpressions.Regex.Replace(p.Subject, @"^((re|r|fwd|fw|i|inoltro):\s*)+", "",
                                                               System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (kind is ReplyKind.Reply or ReplyKind.ReplyAll)
        {
            var target = p.ReplyTo.Count > 0 ? p.ReplyTo : [p.From];
            d.To = string.Join(", ", target.Select(a => a.Full));
            if (kind == ReplyKind.ReplyAll)
            {
                var mine = account.Email.ToLowerInvariant();
                var others = p.To.Concat(p.Cc).Where(a => a.Email.ToLowerInvariant() != mine && target.All(t => t.Email != a.Email));
                d.Cc = string.Join(", ", others.Select(a => a.Full));
            }
            d.Subject = "Re: " + bare;
            d.Quote = $"\n\nIl {when}, {p.From.Display} ha scritto:\n{quoted}";
            d.InReplyTo = p.MessageId;
            d.References = string.Join(' ', new[] { p.References, p.MessageId }.Where(x => x.Length > 0));
            d.ReplyingToId = summaryId;
        }
        else
        {
            d.Subject = "Fwd: " + bare;
            d.Quote = $"\n\n---------- Messaggio inoltrato ----------\nDa: {p.From.Full}\nData: {when}\nOggetto: {p.Subject}\nA: {string.Join(", ", p.To.Select(a => a.Full))}\n\n{p.PlainText}";
            d.Attachments.AddRange(p.Attachments.Where(a => !a.IsInline).Select(a => new OutgoingAttachment { FileName = a.FileName, MimeType = a.MimeType, Data = a.Data }));
        }
        d.Body = d.Quote;
        ApplyDefaults(d, true);
        return d;
    }

    private OutgoingMessage Outgoing(ComposeDraft d, Account account)
    {
        var m = new OutgoingMessage
        {
            From = account.Sender, To = MimeHelpers.ParseAddresses(d.To), Cc = MimeHelpers.ParseAddresses(d.Cc), Bcc = MimeHelpers.ParseAddresses(d.Bcc),
            Subject = d.Subject, TextBody = d.Body, InReplyTo = d.InReplyTo, References = d.References, Priority = d.Priority,
            RequestReadReceipt = d.ReadReceipt,
        };
        if (d.IsHtml)
        {
            m.HtmlBody = d.ExpandedHtml;
            m.TextBody = HtmlMail.ToPlain(m.HtmlBody).Trim();
        }
        else if (SignatureById(d.SignatureId) is { IsHtml: true } sig)
        {
            // Testo semplice con una firma HTML (per esempio con il logo): si aggiunge la versione HTML.
            m.HtmlBody = HtmlMail.Render(d.Body, d.InsertedSignature, d.Quote, sig.Html);
        }
        m.Attachments.AddRange(d.Attachments);
        return m;
    }

    public async Task SendAsync(ComposeDraft d)
    {
        var account = Account(d.AccountId) ?? throw new MailException("Account non trovato.");
        var message = Outgoing(d, account);
        if (message.Recipients.Count == 0) throw new MailException("Indica almeno un destinatario valido.");
        var honored = await Provider(account).SendAsync(message.Build(), account.Email, message.Recipients, d.DeliveryReceipt);
        Store.Harvest(message.To.Concat(message.Cc).Concat(message.Bcc));
        Contacts = Store.Contacts();
        Changed(nameof(Contacts));
        if (d.ReplyingToId is { } id) SetFlag(MailFlags.Answered, true, new HashSet<string> { id });
        if (d.ReadReceipt || d.DeliveryReceipt)
        {
            Store.Track(new TrackedMessage
            {
                Id = ReceiptParser.Normalize(message.MessageId), AccountId = account.Id, Subject = message.Subject, SentAt = DateTime.UtcNow,
                Recipients = message.Recipients.Select(r => r.ToLowerInvariant()).ToList(), AskedRead = d.ReadReceipt, AskedDelivery = d.DeliveryReceipt && honored,
            });
            ReloadTracked();
        }
        Say(honored ? "Messaggio inviato." : "Messaggio inviato, ma questo server di posta non supporta la ricevuta di consegna.", !honored);
        if (FoldersOf(account.Id).FirstOrDefault(f => f.Role == FolderRole.Sent) is { } sent) await SafeAsync(() => SyncFolderAsync(sent));
        if (message.Recipients.Any(r => r.Equals(account.Email, StringComparison.OrdinalIgnoreCase))
            && FoldersOf(account.Id).FirstOrDefault(f => f.Role == FolderRole.Inbox) is { } inbox) await SafeAsync(() => SyncFolderAsync(inbox));
    }

    public async Task SaveDraftAsync(ComposeDraft d)
    {
        var account = Account(d.AccountId) ?? throw new MailException("Account non trovato.");
        var folder = FoldersOf(account.Id).FirstOrDefault(f => f.Role == FolderRole.Drafts) ?? throw new MailException("Questo account non ha una cartella Bozze.");
        await Provider(account).AppendAsync(Outgoing(d, account).Build(), folder, MailFlags.Draft | MailFlags.Seen, DateTime.UtcNow);
        Say("Bozza salvata.");
        await SafeAsync(() => SyncFolderAsync(folder));
    }

    // MARK: Calendario e contatti

    public void Save(CalendarEvent e) { Store.Save(e); Events = Store.Events(); Changed(nameof(Events)); }
    public void Delete(CalendarEvent e) { Store.DeleteEvent(e.Id); Events = Store.Events(); Changed(nameof(Events)); }

    public void ImportEvents(byte[] data)
    {
        var parsed = Ics.Parse(System.Text.Encoding.UTF8.GetString(data));
        foreach (var e in parsed) Store.Save(e);
        Events = Store.Events();
        Changed(nameof(Events));
        Say(parsed.Count == 0 ? "Nessun evento trovato nel file." : $"{parsed.Count} eventi aggiunti al calendario.", parsed.Count == 0);
    }

    public void Save(Contact c) { Store.Save(c); Contacts = Store.Contacts(); Changed(nameof(Contacts)); }
    public void Delete(Contact c) { Store.DeleteContact(c.Id); Contacts = Store.Contacts(); Changed(nameof(Contacts)); }

    public void ImportContacts(byte[] data)
    {
        var parsed = VCard.Parse(System.Text.Encoding.UTF8.GetString(data));
        foreach (var c in parsed) Store.Save(c);
        Contacts = Store.Contacts();
        Changed(nameof(Contacts));
        Say(parsed.Count == 0 ? "Nessun contatto trovato nel file." : $"{parsed.Count} contatti importati.", parsed.Count == 0);
    }

    // MARK: Archivio

    public List<SnapshotInfo> Snapshots { get; private set; } = [];
    public BackupProgress? BackupProgress { get; private set; }
    public (int Done, int Total)? RestoreProgress { get; private set; }
    public string ArchiveName { get; private set; } = "Archivio Inbooox";
    public int ArchiveCount { get; private set; }
    public long ArchiveBytes { get; private set; }
    public ArchiveReport? LastReport { get; private set; }
    public bool IsVerifying { get; private set; }
    public bool IsBackingUp => BackupProgress is not null;
    private BackupRepository? _repo;
    private CancellationTokenSource? _backupCts;

    private BackupRepository Repository()
    {
        if (_repo is not null && _repo.Root == Settings.BackupRoot) return _repo;
        _repo?.Dispose();
        _repo = new BackupRepository(Settings.BackupRoot);
        return _repo;
    }

    private void ArchiveChanged() => Changed("Archive");

    public void ReloadSnapshots()
    {
        try
        {
            var repo = Repository();
            Snapshots = repo.Snapshots();
            ArchiveName = repo.Manifest.Name;
            ArchiveCount = repo.UniqueCount();
            ArchiveChanged();
            _ = Task.Run(() => (repo.RebuildIndex(), repo.DiskUsage())).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;
                ArchiveBytes = t.Result.Item2;
                if (t.Result.Item1 > 0) ArchiveCount = repo.UniqueCount();
                ArchiveChanged();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        catch (Exception e) { Snapshots = []; Report(e); ArchiveChanged(); }
    }

    /// <summary>Passa a un altro archivio: una cartella nuova o un archivio Inbooox già esistente (anche creato su Mac).</summary>
    public void SetBackupRoot(string path)
    {
        var existing = BackupRepository.LooksLikeArchive(path);
        Settings.BackupRoot = path;
        if (!Settings.ArchiveRoots.Contains(path)) Settings.ArchiveRoots.Add(path);
        Settings.Save();
        LastReport = null;
        ReloadSnapshots();
        Say(existing ? $"Archivio \"{ArchiveName}\" collegato: {Snapshots.Count} snapshot disponibili." : $"Nuovo archivio creato in {Path.GetFileName(path)}.");
    }

    public void RenameArchive(string name)
    {
        try { Repository().Rename(name.Trim()); ArchiveName = name.Trim(); ArchiveChanged(); } catch (Exception e) { Report(e); }
    }

    public Task<List<SnapshotEntry>> ArchiveEntriesAsync(string search)
    {
        var repo = Repository();
        return Task.Run(() => repo.SearchAll(search));
    }

    public Task<Snapshot?> LoadSnapshotAsync(string id)
    {
        var repo = Repository();
        return Task.Run<Snapshot?>(() => { try { return repo.Load(id); } catch { return null; } });
    }

    public ParsedMessage? SnapshotMessage(SnapshotEntry e)
    {
        try { return new ParsedMessage(Repository().Data(e.Sha256)); } catch { return null; }
    }

    public void VerifyArchive()
    {
        if (IsVerifying) return;
        var repo = Repository();
        IsVerifying = true;
        ArchiveChanged();
        _ = Task.Run(repo.Verify).ContinueWith(t =>
        {
            IsVerifying = false;
            if (t.IsCompletedSuccessfully)
            {
                LastReport = t.Result;
                ArchiveCount = repo.UniqueCount();
                if (t.Result.IsHealthy) Say($"Archivio integro: {t.Result.Objects} messaggi verificati, {Ui.Bytes(t.Result.Bytes)}.");
                else Say($"Trovati problemi: {t.Result.Corrupted.Count} file danneggiati, {t.Result.Missing} mancanti.", true);
            }
            else if (t.Exception is not null) Report(t.Exception.InnerException ?? t.Exception);
            ArchiveChanged();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void DeleteSnapshot(SnapshotInfo info)
    {
        try { Say($"Snapshot eliminato, liberati {Ui.Bytes(Repository().Delete(info.Id))}."); } catch (Exception e) { Report(e); }
        ReloadSnapshots();
    }

    /// <summary>Cartelle incluse di default in un backup: tutto tranne spam e cestino (e i doppioni di Gmail).</summary>
    public List<Folder> DefaultBackupFolders() =>
        Accounts.SelectMany(a => FoldersOf(a.Id).Where(f => f.Role is not (FolderRole.Spam or FolderRole.Trash)
                                                             && !(a.Kind == AccountKind.Gmail && f.Role is FolderRole.Starred or FolderRole.Archive))).ToList();

    private List<BackupSource> Sources(IEnumerable<string> folderIds)
    {
        var chosen = folderIds.ToHashSet();
        return Accounts.Select(a => (a, fs: FoldersOf(a.Id).Where(f => chosen.Contains(f.Id)).ToList()))
                       .Where(x => x.fs.Count > 0).Select(x => new BackupSource(Provider(x.a), x.fs)).ToList();
    }

    private void SetProgress(BackupProgress? p) { BackupProgress = p; ArchiveChanged(); }

    public void StartBackup(BackupOptions options, bool automatic = false)
    {
        if (_backupCts is not null) return;
        var sources = Sources(options.FolderIds);
        if (sources.Count == 0) { Say("Scegli almeno una cartella.", true); return; }
        _backupCts = new CancellationTokenSource();
        var ct = _backupCts.Token;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SetProgress(new BackupProgress("Preparazione…", 0, 0, 0, 0));
        _ = RunBackupAsync();

        async Task RunBackupAsync()
        {
            try
            {
                var repo = Repository();
                var info = await BackupEngine.RunAsync(repo, sources, options, p => dispatcher.BeginInvoke(() => { if (_backupCts is not null) SetProgress(p); }), automatic, ct: ct);
                if (automatic) foreach (var old in repo.Snapshots().Where(s => s.IsAutomatic == true).Skip(Settings.AutoBackupKeep)) repo.Delete(old.Id);
                Say($"Backup completato: {info.MessageCount} messaggi, {info.NewObjects} nuovi." + (info.Failed > 0 ? $" {info.Failed} non scaricati." : ""), info.Failed > 0);
            }
            catch (OperationCanceledException) { Say("Backup annullato. I messaggi già scaricati restano nell'archivio."); }
            catch (Exception e) { Report(e); }
            finally { _backupCts = null; SetProgress(null); ReloadSnapshots(); }
        }
    }

    public void CancelBackup() => _backupCts?.Cancel();

    private void MaybeAutoBackup()
    {
        var interval = Settings.AutoBackupInterval switch { "daily" => TimeSpan.FromDays(1), "weekly" => TimeSpan.FromDays(7), _ => (TimeSpan?)null };
        if (interval is null || IsBackingUp || Accounts.Count == 0 || DateTime.Now - Settings.LastAutoBackup < interval) return;
        var ids = DefaultBackupFolders().Select(f => f.Id).ToList();
        if (ids.Count == 0) return;
        Settings.LastAutoBackup = DateTime.Now;
        Settings.Save();
        StartBackup(new BackupOptions { FolderIds = ids, Note = "Backup automatico" }, automatic: true);
    }

    /// <summary>Salva nell'archivio la posta più vecchia di <paramref name="before"/>. Sul server non viene tolto nulla.</summary>
    public void ArchiveOldMail(IEnumerable<string> folderIds, DateTime before, string note)
    {
        if (_backupCts is not null) return;
        var sources = Sources(folderIds);
        if (sources.Count == 0) { Say("Scegli almeno una cartella.", true); return; }
        _backupCts = new CancellationTokenSource();
        var ct = _backupCts.Token;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SetProgress(new BackupProgress("Preparazione…", 0, 0, 0, 0));
        _ = Run();

        async Task Run()
        {
            try
            {
                var info = await ArchiveEngine.ArchiveAsync(Repository(), sources, before, note, p => dispatcher.BeginInvoke(() => { if (_backupCts is not null) SetProgress(p); }), ct);
                Say($"Archiviati {info.MessageCount} messaggi. Restano anche sul server: ne hai una doppia copia.");
            }
            catch (OperationCanceledException) { Say("Archiviazione interrotta. La posta sul server non è stata toccata."); }
            catch (Exception e) { Report(e); }
            finally { _backupCts = null; SetProgress(null); ReloadSnapshots(); }
        }
    }

    /// <summary>Voci che oggi sul server non ci sono più.</summary>
    public async Task<HashSet<string>> MissingOnServerAsync(IReadOnlyList<SnapshotEntry> entries)
    {
        var missing = new HashSet<string>();
        foreach (var group in entries.GroupBy(e => e.FolderKey))
        {
            var first = group.First();
            var account = Account(first.AccountId) ?? Accounts.FirstOrDefault(a => a.Email.Equals(first.AccountEmail, StringComparison.OrdinalIgnoreCase));
            if (account is null) continue;
            if (FoldersOf(account.Id).FirstOrDefault(f => f.Path == first.FolderPath) is not { } folder)
            {
                missing.UnionWith(group.Select(e => e.Id));
                continue;
            }
            var present = await Provider(account).ExistingMessageIdsAsync(folder, group.Select(e => e.MessageId).Where(m => m.Length > 0).ToHashSet());
            missing.UnionWith(group.Where(e => e.MessageId.Length > 0 && !present.Contains(e.MessageId)).Select(e => e.Id));
        }
        return missing;
    }

    public async Task RestoreAsync(IReadOnlyList<SnapshotEntry> entries, Account account, Folder? folder, bool skipExisting)
    {
        if (RestoreProgress is not null) return;
        RestoreProgress = (0, entries.Count);
        ArchiveChanged();
        var dispatcher = Dispatcher.CurrentDispatcher;
        try
        {
            var report = await RestoreEngine.RestoreAsync(Repository(), entries, Provider(account), folder, skipExisting,
                (done, total) => dispatcher.BeginInvoke(() => { if (RestoreProgress is not null) { RestoreProgress = (done, total); ArchiveChanged(); } }));
            var text = $"Ripristinati {report.Restored} messaggi";
            if (report.Skipped > 0) text += $", {report.Skipped} già presenti";
            if (report.Failed > 0) text += $", {report.Failed} non riusciti ({report.Errors.FirstOrDefault()})";
            Say(text + ".", report.Failed > 0);
            await SyncAsync(account);
        }
        catch (Exception e) { Report(e); }
        finally { RestoreProgress = null; ArchiveChanged(); }
    }

    public void ExportEntries(IReadOnlyList<SnapshotEntry> entries, bool asMbox, string path)
    {
        try
        {
            if (asMbox) Repository().ExportMbox(entries, path); else Repository().ExportEml(entries, path);
            Say($"Esportati {entries.Count} messaggi.");
        }
        catch (Exception e) { Report(e); }
    }

    /// <summary>Porta nella timeline gli snapshot di un altro archivio Inbooox.</summary>
    public void ImportArchive(string path)
    {
        if (_backupCts is not null) return;
        if (!BackupRepository.LooksLikeArchive(path)) { Say("Questa cartella non è un archivio Inbooox (mancano le cartelle snapshots e objects).", true); return; }
        _backupCts = new CancellationTokenSource();
        var dispatcher = Dispatcher.CurrentDispatcher;
        SetProgress(new BackupProgress("Importo l'archivio…", 0, 0, 0, 0));
        _ = Run();

        async Task Run()
        {
            try
            {
                var repo = Repository();
                var result = await Task.Run(() => repo.ImportArchive(new BackupRepository(path),
                    (done, total) => dispatcher.BeginInvoke(() => SetProgress(new BackupProgress("Importo gli snapshot", done, total, 0, 0)))));
                if (result.Snapshots == 0) Say("Nessun backup nuovo: quelli di questo archivio sono già nella timeline.");
                else Say($"Importati {result.Snapshots} backup ({result.NewObjects} messaggi nuovi)" + (result.Skipped > 0 ? $"; {result.Skipped} messaggi danneggiati saltati." : "."), result.Skipped > 0);
            }
            catch (Exception e) { Report(e); }
            finally { _backupCts = null; SetProgress(null); ReloadSnapshots(); }
        }
    }

    public void ImportMail(IReadOnlyList<string> files)
    {
        try
        {
            var raws = new List<byte[]>();
            foreach (var f in files)
            {
                var data = File.ReadAllBytes(f);
                if (Path.GetExtension(f).Equals(".eml", StringComparison.OrdinalIgnoreCase)) raws.Add(data); else raws.AddRange(BackupRepository.SplitMbox(data));
            }
            if (raws.Count == 0) { Say("Nessun messaggio trovato nei file scelti.", true); return; }
            var label = files.Count == 1 ? Path.GetFileNameWithoutExtension(files[0]) : "Posta importata";
            var info = Repository().ImportMessages(raws, label, $"Importato da {(files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} file")}");
            Say($"Importati {info.MessageCount} messaggi nell'archivio.");
        }
        catch (Exception e) { Report(e); }
        ReloadSnapshots();
    }

    // MARK: Aspetto

    public void SetAccent(string hex)
    {
        Settings.AccentHex = hex;
        Settings.Save();
        Theme.Apply(hex);
        Changed("Accent");
    }

    public static string It(DateTime d, string format) => d.ToString(format, CultureInfo.GetCultureInfo("it-IT"));
}
