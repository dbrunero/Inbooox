using System.Text;
using System.Text.Json;

namespace Inbooox.Core;

/// <summary>Account dimostrativo, tutto in locale: serve per provare l'app (e nei test) senza credenziali.</summary>
public sealed class DemoProvider : IMailProvider
{
    public Account Account { get; }
    private readonly string? _file;
    private readonly object _lock = new();

    private sealed class Stored { public int Uid { get; set; } public byte[] Raw { get; set; } = []; public int Flags { get; set; } }
    private sealed class State { public int NextUid { get; set; } = 1; public Dictionary<string, List<Stored>> Boxes { get; set; } = []; }
    private State _state = new();

    private static readonly (string Path, string Name, FolderRole Role)[] Standard =
    [
        ("INBOX", "Posta in arrivo", FolderRole.Inbox), ("Sent", "Inviata", FolderRole.Sent), ("Drafts", "Bozze", FolderRole.Drafts),
        ("Archive", "Archivio", FolderRole.Archive), ("Spam", "Spam", FolderRole.Spam), ("Trash", "Cestino", FolderRole.Trash),
    ];

    /// <param name="file">Dove salvare lo stato; null lo tiene solo in memoria.</param>
    public DemoProvider(Account account, string? file, bool seed = true)
    {
        Account = account;
        _file = file;
        if (file is not null && File.Exists(file))
        {
            try { _state = JsonSerializer.Deserialize<State>(File.ReadAllText(file)) ?? new State(); return; } catch { }
        }
        foreach (var s in Standard) _state.Boxes[s.Path] = [];
        if (seed) Seed();
        Persist();
    }

    private void Persist()
    {
        if (_file is null) return;
        File.WriteAllText(_file, JsonSerializer.Serialize(_state));
    }

    private void Add(byte[] raw, string path, MailFlags flags)
    {
        if (!_state.Boxes.TryGetValue(path, out var list)) _state.Boxes[path] = list = [];
        list.Add(new Stored { Uid = _state.NextUid++, Raw = raw, Flags = (int)flags });
    }

    private void Seed()
    {
        var me = Account.Sender;
        byte[] Make(string name, string email, string subject, string body, double daysAgo, bool bulk = false, OutgoingAttachment? attachment = null, bool outgoing = false)
        {
            var other = new EmailAddress(name, email);
            var m = new OutgoingMessage
            {
                From = outgoing ? me : other, To = [outgoing ? other : me], Subject = subject, TextBody = body,
                Date = DateTime.Now.AddDays(-daysAgo),
            };
            if (attachment is not null) m.Attachments.Add(attachment);
            var mime = m.ToMime();
            if (bulk) mime.Headers.Add("List-Unsubscribe", $"<mailto:stop@{email.Split('@').Last()}>");
            using var ms = new MemoryStream();
            mime.WriteTo(MimeHelpers.Crlf, ms);
            return ms.ToArray();
        }
        var ics = Ics.Export([new CalendarEvent { Title = "Sopralluogo cantiere", Start = DateTime.Now.AddDays(3), End = DateTime.Now.AddDays(3).AddMinutes(90), Location = "Via Roma 12, Torino" }]);
        Add(Make("Giulia Ferrero", "giulia.ferrero@example.com", "Preventivo ristrutturazione: versione aggiornata",
            "Ciao,\n\nti allego il preventivo rivisto dopo il sopralluogo di martedì. Ho separato le voci dell'impianto elettrico come avevi chiesto.\n\nFammi sapere se possiamo procedere entro venerdì, così blocco la squadra.\n\nGiulia",
            0.1, attachment: new OutgoingAttachment { FileName = "preventivo-rev2.txt", MimeType = "text/plain", Data = Encoding.UTF8.GetBytes("Preventivo rev. 2\nDemolizioni: 1.800 €\nImpianto elettrico: 4.200 €\nTotale: 6.000 €\n") }), "INBOX", MailFlags.None);
        Add(Make("Marco Bianchi", "marco.bianchi@example.com", "Sopralluogo cantiere giovedì",
            "Buongiorno,\n\nconfermo il sopralluogo. In allegato l'invito da aggiungere al calendario.\n\nMarco",
            0.6, attachment: new OutgoingAttachment { FileName = "sopralluogo.ics", MimeType = "text/calendar", Data = Encoding.UTF8.GetBytes(ics) }), "INBOX", MailFlags.None);
        Add(Make("Banca Esempio", "notifiche@banca.example.com", "Estratto conto di ottobre disponibile",
            "Gentile cliente,\n\nil tuo estratto conto di ottobre è disponibile nell'area riservata.", 1.2, bulk: true), "INBOX", MailFlags.None);
        Add(Make("Sara Colombo", "sara.colombo@example.com", "Re: Cena sabato?", "Perfetto per le 20:30. Porto io il dolce!\n\nSara", 1.5), "INBOX", MailFlags.Seen | MailFlags.Flagged);
        Add(Make("Treni Esempio", "biglietti@treni.example.com", "Il tuo biglietto Torino–Milano",
            "Grazie per il tuo acquisto.\nPartenza: Torino Porta Nuova 08:10\nArrivo: Milano Centrale 09:05\nCarrozza 6, posto 14A", 2.4, bulk: true), "INBOX", MailFlags.Seen);
        Add(Make("Luca Moretti", "luca.moretti@example.com", "Foto del matrimonio: selezione finale",
            "Ciao,\n\nho caricato la selezione finale. Sono 240 scatti, dimmi se vuoi togliere o aggiungere qualcosa prima della stampa dell'album.\n\nLuca", 3.2), "INBOX", MailFlags.Seen);
        Add(Make("Newsletter Design", "news@design.example.com", "10 palette che funzionano davvero",
            "Questa settimana: palette, tipografia e tre strumenti gratuiti da provare.", 4.0, bulk: true), "INBOX", MailFlags.None);
        Add(Make("Elena Russo", "elena.russo@example.com", "Contratto firmato",
            "Buonasera,\n\nle confermo la ricezione del contratto firmato. Procediamo con l'attivazione dal primo del mese.\n\nCordiali saluti,\nElena Russo", 6.5), "INBOX", MailFlags.Seen | MailFlags.Answered);
        Add(Make("Assicurazioni Esempio", "polizze@assicura.example.com", "Rinnovo polizza auto 2022",
            "La tua polizza scade tra 30 giorni. Ecco le condizioni di rinnovo.", 1460), "INBOX", MailFlags.Seen);
        Add(Make("Paolo Greco", "paolo.greco@example.com", "Vecchio progetto: file sorgenti",
            "Ti rimando i sorgenti del progetto del 2020, nel caso servissero ancora.\n\nPaolo", 2100), "INBOX", MailFlags.Seen | MailFlags.Flagged);
        Add(Make("Giulia Ferrero", "giulia.ferrero@example.com", "Re: Preventivo ristrutturazione",
            "Grazie Giulia, lo guardo stasera e ti rispondo domani mattina.", 0.05, outgoing: true), "Sent", MailFlags.Seen);
        Add(Make("Sara Colombo", "sara.colombo@example.com", "Cena sabato?",
            "Ciao Sara, ci siete sabato sera? Pensavo verso le 20:30 da noi.", 1.7, outgoing: true), "Sent", MailFlags.Seen);
        Add(Make("Ufficio Tecnico", "tecnico@comune.example.com", "Richiesta documenti",
            "Buongiorno, vorrei sapere quali documenti servono per ", 0.3, outgoing: true), "Drafts", MailFlags.Seen | MailFlags.Draft);
        Add(Make("Studio Fiscale", "studio@fiscale.example.com", "Dichiarazione 2021: ricevuta",
            "In allegato la ricevuta di presentazione. La conservi per cinque anni.", 1700), "Archive", MailFlags.Seen);
        Add(Make("Vincite Subito", "premi@lotteria.example.com", "Hai vinto un premio!!!",
            "Clicca qui per riscattare il tuo premio.", 0.9, bulk: true), "Spam", MailFlags.None);
    }

    private Folder FolderOf(string path)
    {
        var known = Standard.FirstOrDefault(s => s.Path == path);
        var list = _state.Boxes.GetValueOrDefault(path) ?? [];
        return new Folder(Account.Id, path, known.Name ?? path, known.Name is null ? FolderRole.Other : known.Role,
                          list.Count(s => !((MailFlags)s.Flags).HasFlag(MailFlags.Seen)), list.Count);
    }

    public Task<IReadOnlyList<Folder>> ListFoldersAsync(CancellationToken ct = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<Folder>>(_state.Boxes.Keys.Select(FolderOf)
                .OrderBy(f => (int)f.Role).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    private string Key(Folder folder, int uid) => $"demo|{Account.Email}|{folder.Path}|{uid}";

    private MailSummary SummaryOf(Folder folder, Stored s)
    {
        var p = new ParsedMessage(s.Raw);
        return new MailSummary
        {
            AccountId = Account.Id, FolderId = folder.Id, RemoteId = s.Uid.ToString(), RemoteKey = Key(folder, s.Uid),
            MessageId = p.MessageId, Subject = p.Subject, From = p.From, To = p.To, Cc = p.Cc, Date = p.Date ?? DateTime.UtcNow,
            Flags = (MailFlags)s.Flags, Snippet = p.Snippet, HasAttachments = p.HasRealAttachments, Size = s.Raw.Length, IsBulk = p.IsBulk,
        };
    }

    public Task<IReadOnlyList<MailSummary>> FetchSummariesAsync(Folder folder, FetchQuery query, CancellationToken ct = default)
    {
        lock (_lock)
        {
            IEnumerable<MailSummary> list = (_state.Boxes.GetValueOrDefault(folder.Path) ?? []).Select(s => SummaryOf(folder, s)).Where(m =>
                !(query.Since is { } since && m.Date < since.ToUniversalTime()) &&
                !(query.Before is { } before && m.Date >= before.ToUniversalTime()) &&
                !(query.FlaggedOnly && !m.Flags.HasFlag(MailFlags.Flagged)) &&
                !(query.UnreadOnly && m.Flags.HasFlag(MailFlags.Seen)))
                .OrderByDescending(m => m.Date);
            if (query.Limit is { } limit) list = list.Take(limit);
            return Task.FromResult<IReadOnlyList<MailSummary>>(list.ToList());
        }
    }

    public async Task<IReadOnlyList<MessageRef>> ListRefsAsync(Folder folder, FetchQuery query, CancellationToken ct = default) =>
        (await FetchSummariesAsync(folder, query, ct)).Select(m => new MessageRef(m.RemoteId, m.RemoteKey)).ToList();

    public Task<IReadOnlyDictionary<string, MessageState>> FetchStatesAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var wanted = remoteIds.ToHashSet();
            return Task.FromResult<IReadOnlyDictionary<string, MessageState>>((_state.Boxes.GetValueOrDefault(folder.Path) ?? [])
                .Where(s => wanted.Contains(s.Uid.ToString()))
                .ToDictionary(s => s.Uid.ToString(), s => new MessageState((MailFlags)s.Flags, s.Raw.Length)));
        }
    }

    public Task<byte[]> FetchRawAsync(Folder folder, string remoteId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var s = (_state.Boxes.GetValueOrDefault(folder.Path) ?? []).FirstOrDefault(x => x.Uid.ToString() == remoteId)
                    ?? throw new MailException("Messaggio non trovato.");
            return Task.FromResult(s.Raw);
        }
    }

    public Task SetFlagsAsync(Folder folder, IReadOnlyList<string> remoteIds, MailFlags add, MailFlags remove, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var wanted = remoteIds.ToHashSet();
            foreach (var s in _state.Boxes.GetValueOrDefault(folder.Path) ?? [])
                if (wanted.Contains(s.Uid.ToString())) s.Flags = (int)(((MailFlags)s.Flags | add) & ~remove);
            Persist();
        }
        return Task.CompletedTask;
    }

    public Task MoveAsync(Folder folder, IReadOnlyList<string> remoteIds, Folder to, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var wanted = remoteIds.ToHashSet();
            var list = _state.Boxes.GetValueOrDefault(folder.Path) ?? [];
            var moving = list.Where(s => wanted.Contains(s.Uid.ToString())).ToList();
            list.RemoveAll(s => wanted.Contains(s.Uid.ToString()));
            foreach (var m in moving) Add(m.Raw, to.Path, (MailFlags)m.Flags);
            Persist();
        }
        return Task.CompletedTask;
    }

    public Task TrashAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default)
    {
        if (folder.Role != FolderRole.Trash) return MoveAsync(folder, remoteIds, new Folder(Account.Id, "Trash", "Cestino", FolderRole.Trash), ct);
        lock (_lock)
        {
            var wanted = remoteIds.ToHashSet();
            _state.Boxes.GetValueOrDefault(folder.Path)?.RemoveAll(s => wanted.Contains(s.Uid.ToString()));
            Persist();
        }
        return Task.CompletedTask;
    }

    public Task ArchiveAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default) =>
        MoveAsync(folder, remoteIds, new Folder(Account.Id, "Archive", "Archivio", FolderRole.Archive), ct);

    public Task AppendAsync(byte[] raw, Folder to, MailFlags flags, DateTime? date, CancellationToken ct = default)
    {
        lock (_lock) { Add(raw, to.Path, flags); Persist(); }
        return Task.CompletedTask;
    }

    public Task<Folder> CreateFolderAsync(string name, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (!_state.Boxes.ContainsKey(name)) _state.Boxes[name] = [];
            Persist();
            return Task.FromResult(FolderOf(name));
        }
    }

    public Task<ISet<string>> ExistingMessageIdsAsync(Folder folder, ISet<string> among, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var present = (_state.Boxes.GetValueOrDefault(folder.Path) ?? []).Select(s => new ParsedMessage(s.Raw).MessageId).ToHashSet();
            return Task.FromResult<ISet<string>>(among.Where(present.Contains).ToHashSet());
        }
    }

    public Task<bool> SendAsync(byte[] raw, string from, IReadOnlyList<string> recipients, bool deliveryReceipt, CancellationToken ct = default)
    {
        lock (_lock)
        {
            Add(raw, "Sent", MailFlags.Seen);
            if (recipients.Any(r => r.Equals(Account.Email, StringComparison.OrdinalIgnoreCase))) Add(raw, "INBOX", MailFlags.None);
            Persist();
        }
        return Task.FromResult(true);
    }
}
