import SwiftUI
import AppKit
import UserNotifications
import InboooxCore

enum Module: String, CaseIterable, Identifiable {
    case mail, calendar, contacts, backup
    var id: String { rawValue }
    var title: String {
        switch self {
        case .mail: return "Posta"
        case .calendar: return "Calendario"
        case .contacts: return "Contatti"
        case .backup: return "Archivio"
        }
    }
    var icon: String {
        switch self {
        case .mail: return "envelope"
        case .calendar: return "calendar"
        case .contacts: return "person.2"
        case .backup: return "archivebox"
        }
    }
}

enum UnifiedKind: String, Hashable { case inbox, flagged, unread, trash, tracked }

enum MailboxSelection: Hashable {
    case unified(UnifiedKind)
    case folder(String)
    case space(String)
}

enum FocusFilter: String, CaseIterable, Identifiable {
    case all = "Tutti", primary = "Principale", other = "Altro"
    var id: String { rawValue }
}

struct OpenedMessage {
    var summary: MessageSummary
    var parsed: ParsedMessage
}

struct ComposeDraft: Identifiable {
    var id = UUID()
    var accountID: String
    var to = ""
    var cc = ""
    var bcc = ""
    var subject = ""
    var body = ""
    var inReplyTo = ""
    var references = ""
    var attachments: [OutgoingAttachment] = []
    var replyingToID: String?
    var priority = MailPriority.normal
    var readReceipt = false
    var deliveryReceipt = false
    /// Firma scelta per questo messaggio (`nil` = nessuna).
    var signatureID: String?
    /// Il blocco di firma esattamente come è stato inserito nel testo, per poterlo sostituire.
    var insertedSignature = ""
    /// Il testo citato (risposta o inoltro): la firma va subito prima.
    var quote = ""
    /// Messaggio in HTML: il testo è codice HTML, con le immagini sostituite da segnaposto (vedi `images`).
    var isHTML = false
    /// Le immagini del messaggio HTML: segnaposto → `data:`.
    var images: [String: String] = [:]

    /// Il codice HTML completo, con le immagini.
    var expandedHTML: String { HTMLMail.expandImages(body, images) }
}

struct Banner: Identifiable {
    let id = UUID()
    var text: String
    var isError: Bool
}

@MainActor
@Observable
final class AppModel {
    let store: MailStore
    let home: URL

    var accounts: [Account] = []
    var folders: [MailFolder] = []
    var module: Module = .mail
    var selection: MailboxSelection? = .unified(.inbox) { didSet { if selection != oldValue { selectionChanged() } } }
    var messages: [MessageSummary] = []
    var selectedIDs: Set<String> = [] { didSet { if selectedIDs != oldValue { openSelection() } } }
    var searchText = "" { didSet { if searchText != oldValue { reloadMessages() } } }
    var focus: FocusFilter = .all { didSet { if focus != oldValue { reloadMessages() } } }
    var opened: OpenedMessage?
    var isLoadingMessage = false
    var syncing: Set<String> = []
    var banner: Banner?
    var drafts: [UUID: ComposeDraft] = [:]
    /// File .eml da aprire (dal Finder o da File › Apri), ciascuno in una finestra propria.
    var filesToOpen: [URL] = []
    /// Messaggi inviati con richiesta di ricevuta, con le ricevute arrivate.
    var tracked: [TrackedMessage] = []
    var trackedSelection: String?
    var showAccountEditor = false
    /// Messaggi del cestino in attesa di conferma per l'eliminazione definitiva.
    var pendingPermanentDelete: Set<String>?
    var confirmEmptyTrash = false

    var events: [CalendarEvent] = []
    var contacts: [Contact] = []
    var signatures: [MailSignature] = []
    /// Casella → firma predefinita.
    var defaultSignatureIDs: [String: String] = [:]

    // Opzioni predefinite per i nuovi messaggi (si possono sempre cambiare messaggio per messaggio).
    var alwaysReadReceipt = UserDefaults.standard.bool(forKey: "alwaysReadReceipt") {
        didSet { UserDefaults.standard.set(alwaysReadReceipt, forKey: "alwaysReadReceipt") }
    }
    var alwaysDeliveryReceipt = UserDefaults.standard.bool(forKey: "alwaysDeliveryReceipt") {
        didSet { UserDefaults.standard.set(alwaysDeliveryReceipt, forKey: "alwaysDeliveryReceipt") }
    }
    var defaultPriority = MailPriority(rawValue: UserDefaults.standard.object(forKey: "defaultPriority") as? Int ?? MailPriority.normal.rawValue) ?? .normal {
        didSet { UserDefaults.standard.set(defaultPriority.rawValue, forKey: "defaultPriority") }
    }
    /// Se falso, le opzioni predefinite valgono solo per i messaggi nuovi e non per risposte e inoltri.
    var defaultsApplyToReplies = UserDefaults.standard.object(forKey: "defaultsApplyToReplies") as? Bool ?? true {
        didSet { UserDefaults.standard.set(defaultsApplyToReplies, forKey: "defaultsApplyToReplies") }
    }

    var spaces: [MailSpace] = []
    var spaceCounts: [String: Int] = [:]
    var rules: [MailRule] = []

    /// Colore principale dell'app, scelto dall'utente (esadecimale).
    var accentHex = UserDefaults.standard.string(forKey: "accentHex") ?? Theme.defaultAccentHex {
        didSet { UserDefaults.standard.set(accentHex, forKey: "accentHex"); Theme.setAccent(hex: accentHex) }
    }

    // Archivi
    var archiveRoots: [String] = []
    var archiveName = "Archivio Inbooox"
    var archiveCount = 0
    var archiveBytes = 0
    var lastReport: ArchiveReport?
    var isVerifying = false
    var autoBackupInterval = UserDefaults.standard.string(forKey: "autoBackupInterval") ?? "off" {
        didSet { UserDefaults.standard.set(autoBackupInterval, forKey: "autoBackupInterval") }
    }
    var autoBackupKeep = max(1, UserDefaults.standard.object(forKey: "autoBackupKeep") as? Int ?? 10) {
        didSet { UserDefaults.standard.set(autoBackupKeep, forKey: "autoBackupKeep") }
    }
    @ObservationIgnored private var handledReceipts = Set(UserDefaults.standard.stringArray(forKey: "handledReceipts") ?? [])

    var snapshots: [SnapshotInfo] = []
    var backupProgress: BackupProgress?
    var restoreProgress: (done: Int, total: Int)?
    var backupRoot: URL
    private var repo: BackupRepository?
    private var backupTask: Task<Void, Never>?
    private var providers: [String: MailProvider] = [:]
    private var limits: [String: Int] = [:]
    private var openTask: Task<Void, Never>?

    var blockRemoteImages = !UserDefaults.standard.bool(forKey: "loadRemoteImages") {
        didSet { UserDefaults.standard.set(!blockRemoteImages, forKey: "loadRemoteImages") }
    }

    init() {
        let fm = FileManager.default
        if let custom = ProcessInfo.processInfo.environment["INBOOOX_HOME"] {
            home = URL(fileURLWithPath: custom)
        } else {
            home = fm.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Inbooox")
        }
        try? fm.createDirectory(at: home, withIntermediateDirectories: true)
        store = try! MailStore(directory: home)
        let isolated = ProcessInfo.processInfo.environment["INBOOOX_HOME"] != nil
        if let saved = UserDefaults.standard.string(forKey: "backupPath"), !isolated {
            backupRoot = URL(fileURLWithPath: saved)
        } else {
            backupRoot = home.appendingPathComponent("Backups")
        }
        archiveRoots = isolated ? [] : (UserDefaults.standard.stringArray(forKey: "archiveRoots") ?? [])
        if !archiveRoots.contains(backupRoot.path) { archiveRoots.insert(backupRoot.path, at: 0) }
        Theme.setAccent(hex: accentHex)
        tracked = store.trackedMessages()
        spaces = store.spaces()
        spaceCounts = store.spaceCounts()
        rules = store.rules()
        migrateSignatures()
        reloadSignatures()
        accounts = store.accounts()
        folders = store.folders()
        events = store.events()
        contacts = store.contacts()
        reloadMessages()
        reloadSnapshots()
        Task { [weak self] in
            await self?.syncAll()
            while !Task.isCancelled {
                self?.maybeAutoBackup()
                try? await Task.sleep(nanoseconds: 300 * 1_000_000_000)
                await self?.syncAll()
            }
        }
    }

    // MARK: Messaggi a schermo

    func say(_ text: String, error: Bool = false) {
        let b = Banner(text: text, isError: error)
        banner = b
        Task { [weak self] in
            try? await Task.sleep(nanoseconds: (error ? 9 : 4) * 1_000_000_000)
            if self?.banner?.id == b.id { self?.banner = nil }
        }
    }

    func report(_ error: Error) {
        if error is CancellationError { return }
        say(error.localizedDescription, error: true)
    }

    // MARK: Account

    func account(_ id: String) -> Account? { accounts.first { $0.id == id } }
    func folder(_ id: String) -> MailFolder? { folders.first { $0.id == id } }
    func folders(of accountID: String) -> [MailFolder] { folders.filter { $0.accountID == accountID } }

    func provider(for account: Account) -> MailProvider {
        if let p = providers[account.id] { return p }
        let id = account.id
        let p: MailProvider
        switch account.kind {
        case .imap:
            p = IMAPProvider(account: account, password: { Keychain.get(Keychain.passwordKey(id)) })
        case .gmail:
            p = GmailProvider(account: account, secrets: { (Keychain.get(Keychain.gmailRefreshKey(id)), Keychain.get(Keychain.gmailSecretKey(id))) })
        case .demo:
            p = DemoProvider(account: account, fileURL: home.appendingPathComponent("demo-\(id).json"))
        }
        providers[id] = p
        return p
    }

    func save(account: Account) {
        store.save(account: account)
        providers[account.id] = nil
        accounts = store.accounts()
        Task { await sync(account) }
    }

    func remove(account: Account) {
        store.deleteAccount(id: account.id)
        reloadSignatures()
        for key in [Keychain.passwordKey(account.id), Keychain.gmailRefreshKey(account.id), Keychain.gmailSecretKey(account.id)] { Keychain.remove(key) }
        try? FileManager.default.removeItem(at: home.appendingPathComponent("demo-\(account.id).json"))
        providers[account.id] = nil
        accounts = store.accounts()
        folders = store.folders()
        selection = .unified(.inbox)
        reloadMessages()
    }

    func addDemoAccount() {
        let n = accounts.filter { $0.kind == .demo }.count
        save(account: Account(kind: .demo, name: n == 0 ? "Demo" : "Demo \(n + 1)", email: "demo@inbooox.example",
                              displayName: "Utente Demo", colorIndex: accounts.count))
    }

    // MARK: Sincronizzazione

    func syncAll() async {
        for account in accounts { await sync(account) }
    }

    func sync(_ account: Account) async {
        guard !syncing.contains(account.id) else { return }
        syncing.insert(account.id)
        defer { syncing.remove(account.id) }
        do {
            let listed = try await provider(for: account).listFolders()
            store.replaceFolders(accountID: account.id, listed)
            folders = store.folders()
            for f in listed where f.role == .inbox || selection == .folder(f.id) {
                try await syncFolder(f)
            }
        } catch {
            report(MailError("\(account.name): \(error.localizedDescription)"))
        }
    }

    func syncFolder(_ folder: MailFolder) async throws {
        guard let account = account(folder.accountID) else { return }
        let known = Set(store.messages(folderID: folder.id).map(\.id))
        let fetched = try await provider(for: account).fetchSummaries(folder: folder, query: FetchQuery(limit: limits[folder.id] ?? 150))
        store.replaceMessages(folderID: folder.id, with: fetched)
        let fresh = fetched.filter { !known.contains($0.id) }
        store.harvest(fresh.filter { !$0.isBulk }.map(\.from))
        contacts = store.contacts()
        if folder.role == .inbox, !known.isEmpty || !rules.isEmpty { await applyRules(to: fresh, in: folder, account: account) }
        if folder.role == .inbox { await checkReceipts(in: folder, account: account) }
        reloadMessages()
    }

    // MARK: Ricevute dei messaggi inviati

    func tracking(for messageID: String) -> TrackedMessage? {
        let id = ReceiptParser.normalize(messageID)
        return id.isEmpty ? nil : tracked.first { $0.id == id }
    }

    /// Cerca tra la posta in arrivo le ricevute dei messaggi tracciati e le collega a loro.
    private func checkReceipts(in folder: MailFolder, account: Account) async {
        guard let oldest = tracked.map(\.sentAt).min() else { return }
        let since = oldest.addingTimeInterval(-3600)
        let candidates = store.messages(folderID: folder.id).filter {
            $0.date >= since && ReceiptParser.mightBeReceipt(subject: $0.subject, from: $0.from.email + " " + $0.from.name) && !store.isReceiptSourceChecked($0.id)
        }
        guard !candidates.isEmpty else { return }
        let provider = provider(for: account)
        var news: [ReceiptReport] = []
        for m in candidates.prefix(40) {
            let raw: Data
            if let cached = store.cachedRaw(id: m.id) { raw = cached }
            else if let fetched = try? await provider.fetchRaw(folder: folder, remoteID: m.remoteID) { raw = fetched }
            else { continue }
            store.markReceiptSourceChecked(m.id)
            for report in ReceiptParser.parse(raw) where store.record(report) { news.append(report) }
        }
        guard !news.isEmpty else { return }
        tracked = store.trackedMessages()
        for report in news { notify(report) }
    }

    private func notify(_ report: ReceiptReport) {
        guard let m = tracked.first(where: { $0.id == report.originalMessageID }) else { return }
        let name = contacts.first { $0.email.lowercased() == report.recipient }?.name ?? ""
        let who = name.isEmpty ? report.recipient : name
        let text: String
        switch report.kind {
        case .read: text = "\(who) ha letto «\(m.subject)»"
        case .delivered: text = "«\(m.subject)» è stato consegnato a \(who)"
        case .delayed: text = "La consegna di «\(m.subject)» a \(who) è in ritardo"
        case .failed: text = "«\(m.subject)» non è stato consegnato a \(who)"
        case .deleted: text = "\(who) ha eliminato «\(m.subject)» senza leggerlo"
        }
        say(text, error: report.kind == .failed)
        let content = UNMutableNotificationContent()
        content.title = report.kind == .read ? "Messaggio letto" : "Ricevuta di consegna"
        content.body = text
        // Fuori da un pacchetto .app (per esempio con swift run) il centro notifiche non esiste.
        guard Bundle.main.bundleIdentifier != nil else { return }
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil))
    }

    func forgetTracking(_ id: String) {
        store.deleteTracked(id: id)
        tracked = store.trackedMessages()
        if trackedSelection == id { trackedSelection = nil }
    }

    /// Applica ai nuovi messaggi in arrivo la prima regola che corrisponde.
    private func applyRules(to fresh: [MessageSummary], in folder: MailFolder, account: Account) async {
        guard !rules.isEmpty else { return }
        let provider = provider(for: account)
        for m in fresh {
            guard let rule = rules.first(where: { $0.matches(m) }) else { continue }
            do {
                switch rule.action {
                case .move:
                    guard let target = folders(of: account.id).first(where: { $0.path == rule.folderPath || $0.name == rule.folderPath }), target.id != folder.id else { continue }
                    try await provider.move(folder: folder, remoteIDs: [m.remoteID], to: target)
                    store.deleteMessages(ids: [m.id])
                    if !m.flags.contains(.seen) { store.adjustUnread(folderID: folder.id, by: -1) }
                case .space:
                    guard spaces.contains(where: { $0.id == rule.spaceID }) else { continue }
                    let raw = try await provider.fetchRaw(folder: folder, remoteID: m.remoteID)
                    store.cache(raw: raw, id: m.id)
                    store.addToSpace(rule.spaceID, raw: raw)
                case .markRead:
                    try await provider.setFlags(folder: folder, remoteIDs: [m.remoteID], add: .seen, remove: [])
                    if !m.flags.contains(.seen) { store.updateFlags(id: m.id, flags: m.flags.union(.seen)); store.adjustUnread(folderID: folder.id, by: -1) }
                case .flag:
                    try await provider.setFlags(folder: folder, remoteIDs: [m.remoteID], add: .flagged, remove: [])
                    store.updateFlags(id: m.id, flags: m.flags.union(.flagged))
                }
            } catch {
                report(MailError("Regola non applicata a \"\(m.subject)\": \(error.localizedDescription)"))
            }
        }
        folders = store.folders()
        spaceCounts = store.spaceCounts()
    }

    func save(rule: MailRule) { store.save(rule: rule); rules = store.rules() }
    func delete(rule: MailRule) { store.deleteRule(id: rule.id); rules = store.rules() }

    // MARK: Cartelle e spazi

    func createFolder(named name: String, in account: Account) {
        let clean = name.trimmingCharacters(in: .whitespaces)
        guard !clean.isEmpty else { return }
        Task {
            do {
                _ = try await provider(for: account).createFolder(named: clean)
                await sync(account)
                say("Cartella \"\(clean)\" creata.")
            } catch { report(error) }
        }
    }

    func save(space: MailSpace) { store.save(space: space); spaces = store.spaces() }

    func delete(space: MailSpace) {
        store.deleteSpace(id: space.id)
        spaces = store.spaces()
        spaceCounts = store.spaceCounts()
        if selection == .space(space.id) { selection = .unified(.inbox) }
    }

    /// Salva nello spazio una copia locale dei messaggi indicati.
    func add(_ ids: Set<String>, to space: MailSpace) {
        let chosen = messages.filter { ids.contains($0.id) }
        guard !chosen.isEmpty else { return }
        Task {
            var added = 0
            for m in chosen {
                do {
                    let raw: Data
                    if m.accountID == "space" { raw = store.spaceRaw(sha: m.remoteID) ?? Data() }
                    else if let cached = store.cachedRaw(id: m.id) { raw = cached }
                    else if let account = account(m.accountID), let folder = folder(m.folderID) {
                        raw = try await provider(for: account).fetchRaw(folder: folder, remoteID: m.remoteID)
                        store.cache(raw: raw, id: m.id)
                    } else { continue }
                    if !raw.isEmpty, store.addToSpace(space.id, raw: raw) { added += 1 }
                } catch { report(error) }
            }
            spaceCounts = store.spaceCounts()
            say(added == 0 ? "Già presenti nello spazio \"\(space.name)\"." : "\(added == 1 ? "1 messaggio salvato" : "\(added) messaggi salvati") nello spazio \"\(space.name)\".")
            if selection == .space(space.id) { reloadMessages() }
        }
    }

    func refresh() {
        Task {
            await syncAll()
            if case .folder(let id) = selection, let f = folder(id) { try? await syncFolder(f) }
        }
    }

    func loadMore() {
        guard case .folder(let id) = selection, let f = folder(id) else { return }
        limits[id] = (limits[id] ?? 150) + 200
        Task { do { try await syncFolder(f) } catch { report(error) } }
    }

    var canLoadMore: Bool {
        guard case .folder(let id) = selection, searchText.isEmpty else { return false }
        return messages.count >= (limits[id] ?? 150)
    }

    private func selectionChanged() {
        selectedIDs = []
        focus = .all
        reloadMessages()
        if case .folder(let id) = selection, let f = folder(id) {
            Task { do { try await syncFolder(f) } catch { report(error) } }
        }
        if case .unified(.trash) = selection {
            let trashFolders = folders.filter { $0.role == .trash }
            Task { for f in trashFolders { do { try await syncFolder(f) } catch { report(error) } } }
        }
    }

    var showsFocusFilter: Bool {
        switch selection {
        case .unified(.inbox): return true
        case .folder(let id): return folder(id)?.role == .inbox
        default: return false
        }
    }

    var listTitle: String {
        switch selection {
        case .unified(.inbox): return "Posta in arrivo"
        case .unified(.flagged): return "Contrassegnati"
        case .unified(.unread): return "Non letti"
        case .unified(.trash): return "Cestino"
        case .unified(.tracked): return "Tracciati"
        case .folder(let id): return folder(id)?.name ?? "Cartella"
        case .space(let id): return spaces.first { $0.id == id }?.name ?? "Spazio"
        case nil: return "Posta"
        }
    }

    func reloadMessages() {
        var base: [MessageSummary]
        let query = searchText.trimmingCharacters(in: .whitespaces)
        if case .space(let id) = selection {
            base = store.spaceMessages(id, search: query)
        } else if !query.isEmpty {
            if case .folder(let id) = selection { base = store.search(query, folderID: id) } else { base = store.search(query, folderID: nil) }
        } else {
            switch selection {
            case .unified(.inbox): base = store.messages(role: .inbox)
            case .unified(.flagged): base = store.messages(withFlag: .flagged, set: true)
            case .unified(.unread): base = store.messages(withFlag: .seen, set: false)
            case .unified(.trash): base = store.messages(role: .trash)
            case .unified(.tracked): base = []
            case .folder(let id): base = store.messages(folderID: id)
            case .space, nil: base = []
            }
        }
        if showsFocusFilter {
            if focus == .primary { base.removeAll { $0.isBulk } }
            if focus == .other { base.removeAll { !$0.isBulk } }
        }
        messages = base
        let visible = Set(base.map(\.id))
        if !selectedIDs.isSubset(of: visible) { selectedIDs = selectedIDs.intersection(visible) }
    }

    // MARK: Lettura

    private func openSelection() {
        openTask?.cancel()
        guard selectedIDs.count == 1, let id = selectedIDs.first, let summary = messages.first(where: { $0.id == id }) else {
            opened = nil
            isLoadingMessage = false
            return
        }
        if opened?.summary.id == id { return }
        opened = nil
        openTask = Task { await open(summary) }
    }

    private func open(_ summary: MessageSummary) async {
        let isSpace = summary.accountID == "space"
        isLoadingMessage = true
        defer { if selectedIDs == [summary.id] || selectedIDs.isEmpty { isLoadingMessage = false } }
        do {
            let raw: Data
            if isSpace {
                guard let local = store.spaceRaw(sha: summary.remoteID) else { throw MailError("La copia locale di questo messaggio non è più disponibile.") }
                raw = local
            } else if let cached = store.cachedRaw(id: summary.id) {
                raw = cached
            } else {
                guard let account = account(summary.accountID), let folder = folder(summary.folderID) else { return }
                raw = try await provider(for: account).fetchRaw(folder: folder, remoteID: summary.remoteID)
                store.cache(raw: raw, id: summary.id)
            }
            if Task.isCancelled { return }
            let parsed = await Task.detached { ParsedMessage(raw: raw) }.value
            if !isSpace { store.setBody(id: summary.id, snippet: parsed.snippet, bodyText: parsed.plainText, hasAttachments: parsed.hasRealAttachments) }
            if Task.isCancelled || selectedIDs != [summary.id] { return }
            opened = OpenedMessage(summary: summary, parsed: parsed)
            if !summary.flags.contains(.seen) { setFlag(.seen, on: true, ids: [summary.id]) } else { reloadMessages() }
        } catch {
            report(error)
        }
    }

    // MARK: Azioni sui messaggi

    private struct Group {
        var account: Account
        var folder: MailFolder
        var messages: [MessageSummary]
    }

    private func groups(_ ids: Set<String>) -> [Group] {
        var out: [String: Group] = [:]
        for m in messages where ids.contains(m.id) {
            guard let a = account(m.accountID), let f = folder(m.folderID) else { continue }
            out[f.id, default: Group(account: a, folder: f, messages: [])].messages.append(m)
        }
        return Array(out.values)
    }

    func setFlag(_ flag: MessageFlags, on: Bool, ids: Set<String>) {
        if case .space(let spaceID) = selection {
            for m in messages where ids.contains(m.id) {
                store.setSpaceFlags(spaceID, sha: m.remoteID, flags: on ? m.flags.union(flag) : m.flags.subtracting(flag))
            }
        }
        for g in groups(ids) {
            var changed: [MessageSummary] = []
            for m in g.messages where m.flags.contains(flag) != on {
                store.updateFlags(id: m.id, flags: on ? m.flags.union(flag) : m.flags.subtracting(flag))
                changed.append(m)
            }
            guard !changed.isEmpty else { continue }
            if flag == .seen { store.adjustUnread(folderID: g.folder.id, by: on ? -changed.count : changed.count) }
            let provider = provider(for: g.account)
            Task {
                do { try await provider.setFlags(folder: g.folder, remoteIDs: changed.map(\.remoteID), add: on ? flag : [], remove: on ? [] : flag) }
                catch { report(error) }
            }
        }
        folders = store.folders()
        reloadMessages()
        if let o = opened, ids.contains(o.summary.id), let fresh = messages.first(where: { $0.id == o.summary.id }) { opened?.summary = fresh }
    }

    func toggleRead(_ ids: Set<String>) {
        let anyUnread = messages.contains { ids.contains($0.id) && !$0.flags.contains(.seen) }
        setFlag(.seen, on: anyUnread, ids: ids)
    }

    func toggleFlag(_ ids: Set<String>) {
        let allFlagged = messages.filter { ids.contains($0.id) }.allSatisfy { $0.flags.contains(.flagged) }
        setFlag(.flagged, on: !allFlagged, ids: ids)
    }

    private enum Relocation { case trash, archive, move(MailFolder) }

    private func relocate(_ ids: Set<String>, _ how: Relocation) {
        if case .space(let spaceID) = selection {
            // In uno spazio "elimina" toglie solo la copia locale: la posta sul server non viene toccata.
            guard case .trash = how else { return say("I messaggi di uno spazio sono copie locali: puoi solo rimuoverli dallo spazio.", error: true) }
            store.removeFromSpace(spaceID, shas: messages.filter { ids.contains($0.id) }.map(\.remoteID))
            spaceCounts = store.spaceCounts()
            selectedIDs = []
            reloadMessages()
            return
        }
        let groups = groups(ids)
        guard !groups.isEmpty else { return }
        // Seleziona il messaggio successivo, come ci si aspetta da un client di posta.
        if let lastIndex = messages.lastIndex(where: { ids.contains($0.id) }) {
            let next = messages[(lastIndex + 1)...].first { !ids.contains($0.id) } ?? messages[..<lastIndex].last { !ids.contains($0.id) }
            selectedIDs = next.map { [$0.id] } ?? []
        }
        for g in groups {
            let unread = g.messages.filter { !$0.flags.contains(.seen) }.count
            store.deleteMessages(ids: g.messages.map(\.id))
            store.adjustUnread(folderID: g.folder.id, by: -unread)
            let provider = provider(for: g.account)
            let remote = g.messages.map(\.remoteID)
            Task {
                do {
                    switch how {
                    case .trash: try await provider.trash(folder: g.folder, remoteIDs: remote)
                    case .archive: try await provider.archive(folder: g.folder, remoteIDs: remote)
                    case .move(let destination): try await provider.move(folder: g.folder, remoteIDs: remote, to: destination)
                    }
                    // Aggiorna la cartella di arrivo, così il messaggio compare subito dove è stato messo.
                    var destination: MailFolder?
                    switch how {
                    case .trash: destination = folders(of: g.account.id).first { $0.role == .trash }
                    case .archive: destination = folders(of: g.account.id).first { $0.role == .archive }
                    case .move(let d): destination = d
                    }
                    if let destination, destination.id != g.folder.id { try? await syncFolder(destination) }
                    if let listed = try? await provider.listFolders() { store.replaceFolders(accountID: g.account.id, listed); folders = store.folders() }
                } catch {
                    report(error)
                    try? await syncFolder(g.folder)
                }
            }
        }
        folders = store.folders()
        reloadMessages()
    }

    /// Fuori dal cestino sposta nel cestino; dentro il cestino chiede conferma ed elimina per sempre.
    func trash(_ ids: Set<String>) {
        if anyInTrash(ids) { pendingPermanentDelete = ids } else { relocate(ids, .trash) }
    }

    func anyInTrash(_ ids: Set<String>) -> Bool {
        messages.contains { ids.contains($0.id) && folder($0.folderID)?.role == .trash }
    }

    var isTrashSelected: Bool {
        switch selection {
        case .unified(.trash): return true
        case .folder(let id): return folder(id)?.role == .trash
        default: return false
        }
    }

    func deleteForever(_ ids: Set<String>) {
        let count = messages.filter { ids.contains($0.id) }.count
        relocate(ids, .trash)
        say(count == 1 ? "Messaggio eliminato definitivamente." : "\(count) messaggi eliminati definitivamente.")
    }

    /// Rimette nella posta in arrivo i messaggi che erano nel cestino.
    func restoreFromTrash(_ ids: Set<String>) {
        let chosen = messages.filter { ids.contains($0.id) }
        for (accountID, list) in Dictionary(grouping: chosen, by: \.accountID) {
            guard let inbox = folders(of: accountID).first(where: { $0.role == .inbox }) else { continue }
            relocate(Set(list.map(\.id)), .move(inbox))
        }
    }

    /// Elimina per sempre tutto il contenuto del cestino mostrato (di un account, o di tutti nella vista unificata).
    func emptyTrash() {
        var targets = folders.filter { $0.role == .trash }
        if case .folder(let id) = selection { targets = targets.filter { $0.id == id } }
        Task {
            var removed = 0
            for trashFolder in targets {
                guard let account = account(trashFolder.accountID) else { continue }
                let provider = provider(for: account)
                do {
                    let refs = try await provider.listRefs(folder: trashFolder, query: FetchQuery())
                    for chunk in refs.map(\.remoteID).chunked(200) {
                        try await provider.trash(folder: trashFolder, remoteIDs: chunk)
                        removed += chunk.count
                    }
                    try await syncFolder(trashFolder)
                } catch { report(error) }
            }
            folders = store.folders()
            selectedIDs = []
            reloadMessages()
            say(removed == 0 ? "Il cestino era già vuoto." : "Cestino svuotato: \(removed) messaggi eliminati definitivamente.")
        }
    }
    func archive(_ ids: Set<String>) { relocate(ids, .archive) }

    func move(_ ids: Set<String>, to destination: MailFolder) {
        let sameAccount = messages.filter { ids.contains($0.id) }.allSatisfy { $0.accountID == destination.accountID }
        guard sameAccount else { return say("Puoi spostare i messaggi solo tra cartelle dello stesso account.", error: true) }
        relocate(ids, .move(destination))
    }

    // MARK: Scrittura

    func defaultAccountID() -> String? {
        if case .folder(let id) = selection, let f = folder(id) { return f.accountID }
        if let o = opened, account(o.summary.accountID) != nil { return o.summary.accountID }
        return accounts.first?.id
    }

    // MARK: Firme

    func reloadSignatures() {
        signatures = store.signatures()
        defaultSignatureIDs = store.defaultSignatures()
    }

    /// Le versioni precedenti avevano una sola firma dentro l'account: diventa la sua firma predefinita.
    private func migrateSignatures() {
        let existing = Set(store.signatures().map(\.accountID))
        for var account in accounts where !account.signature.isEmpty {
            if !existing.contains(account.id) {
                let sig = MailSignature(accountID: account.id, name: "Firma", text: account.signature)
                store.save(signature: sig)
                store.setDefaultSignature(accountID: account.id, signatureID: sig.id)
            }
            account.signature = ""
            store.save(account: account)
        }
        accounts = store.accounts()
    }

    func signatures(of accountID: String) -> [MailSignature] { signatures.filter { $0.accountID == accountID } }

    func defaultSignature(for accountID: String) -> MailSignature? {
        guard let id = defaultSignatureIDs[accountID] else { return nil }
        return signatures.first { $0.id == id }
    }

    @discardableResult
    func addSignature(to accountID: String) -> MailSignature {
        let n = signatures(of: accountID).count
        let sig = MailSignature(accountID: accountID, name: n == 0 ? "Firma" : "Firma \(n + 1)",
                                text: account(accountID).map { $0.displayName.isEmpty ? $0.email : $0.displayName } ?? "")
        store.save(signature: sig)
        // La prima firma di una casella diventa subito la predefinita.
        if n == 0 { store.setDefaultSignature(accountID: accountID, signatureID: sig.id) }
        reloadSignatures()
        return sig
    }

    func save(signature: MailSignature) { store.save(signature: signature); reloadSignatures() }

    func delete(signature: MailSignature) {
        let wasDefault = defaultSignatureIDs[signature.accountID] == signature.id
        store.deleteSignature(id: signature.id)
        reloadSignatures()
        if wasDefault, let next = signatures(of: signature.accountID).first {
            setDefaultSignature(accountID: signature.accountID, signatureID: next.id)
        }
    }

    func setDefaultSignature(accountID: String, signatureID: String?) {
        store.setDefaultSignature(accountID: accountID, signatureID: signatureID)
        reloadSignatures()
    }

    /// Mette nel testo la firma scelta al posto di quella inserita prima (se l'utente non l'ha modificata).
    func applySignature(_ signatureID: String?, to d: inout ComposeDraft) {
        let sig = signatureID.flatMap { id in signatures.first { $0.id == id } }
        let block = signatureBlock(sig, for: &d)
        d.signatureID = block.isEmpty ? nil : signatureID
        d.body = SignatureInsertion.apply(newBlock: block, replacing: d.insertedSignature, in: d.body, quote: d.quote)
        d.insertedSignature = block
    }

    func signature(id: String?) -> MailSignature? { id.flatMap { id in signatures.first { $0.id == id } } }

    /// Il blocco di firma nel formato del messaggio; per l'HTML le immagini diventano segnaposto della bozza.
    private func signatureBlock(_ sig: MailSignature?, for d: inout ComposeDraft) -> String {
        guard let sig else { return "" }
        guard d.isHTML else { return SignatureInsertion.block(for: sig.text) }
        let (html, images) = HTMLMail.collapseImages(sig.htmlContent)
        d.images.merge(images) { a, _ in a }
        return SignatureInsertion.htmlBlock(html)
    }

    /// Passa il messaggio da testo semplice a HTML o viceversa, tenendo al suo posto firma e citazione.
    func setHTML(_ on: Bool, in d: inout ComposeDraft) {
        guard d.isHTML != on else { return }
        let sig = signature(id: d.signatureID)
        let oldBlock = d.insertedSignature
        let quote = d.quote
        let body = d.body
        d.isHTML = on
        if !on { d.images = [:] }
        let newBlock = signatureBlock(sig, for: &d)
        let transform: (String) -> String = on ? HTMLMail.escape : HTMLMail.toPlain
        let (converted, block) = SignatureInsertion.convert(body: body, oldBlock: oldBlock,
                                                            quote: quote, newBlock: newBlock, transform: transform)
        d.body = converted
        d.insertedSignature = block
        d.quote = transform(quote)
    }

    /// Inserisce un'immagine nel messaggio HTML, prima della firma (o in fondo).
    func insertImage(data: Data, mimeType: String, name: String, in d: inout ComposeDraft) throws {
        guard data.count <= HTMLMail.maxImageBytes else {
            throw MailError("L'immagine è troppo grande (\(formatBytes(data.count))): il massimo è \(formatBytes(HTMLMail.maxImageBytes)).")
        }
        if !d.isHTML { setHTML(true, in: &d) }
        let uri = HTMLMail.dataURI(data: data, mimeType: mimeType)
        let token = HTMLMail.token(for: uri)
        d.images[token] = uri
        let tag = "\n" + HTMLMail.imageTag(source: token) + "\n"
        if let r = SignatureInsertion.locate(block: d.insertedSignature, in: d.body, quote: d.quote) {
            d.body.insert(contentsOf: tag, at: r.lowerBound)
        } else if !d.quote.isEmpty, let r = d.body.range(of: d.quote, options: .backwards) {
            d.body.insert(contentsOf: tag, at: r.lowerBound)
        } else {
            d.body += tag
        }
    }

    private func applyDefaults(to d: inout ComposeDraft, isReply: Bool) {
        if !isReply || defaultsApplyToReplies {
            d.readReceipt = alwaysReadReceipt
            d.deliveryReceipt = alwaysDeliveryReceipt
            d.priority = defaultPriority
        }
        applySignature(defaultSignatureIDs[d.accountID], to: &d)
    }

    @discardableResult
    func newDraft(to: String = "") -> UUID? {
        guard let accountID = defaultAccountID(), account(accountID) != nil else {
            say("Aggiungi prima un account.", error: true)
            return nil
        }
        var d = ComposeDraft(accountID: accountID)
        d.to = to
        applyDefaults(to: &d, isReply: false)
        drafts[d.id] = d
        return d.id
    }

    enum ReplyKind { case reply, replyAll, forward }

    func replyDraft(_ kind: ReplyKind) -> UUID? {
        guard let o = opened else { return nil }
        return replyDraft(kind, to: o.parsed, accountID: o.summary.accountID, summaryID: o.summary.id, fallbackDate: o.summary.date)
    }

    /// Risposta o inoltro di un messaggio qualsiasi (anche aperto da un file .eml).
    func replyDraft(_ kind: ReplyKind, to p: ParsedMessage, accountID: String? = nil, summaryID: String? = nil, fallbackDate: Date = Date()) -> UUID? {
        let guess = accounts.first { a in (p.to + p.cc).contains { $0.email.lowercased() == a.email.lowercased() } }
        guard let account = accountID.flatMap({ account($0) }) ?? guess ?? defaultAccountID().flatMap({ account($0) }) ?? accounts.first else { return nil }
        var d = ComposeDraft(accountID: account.id)
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "it_IT")
        formatter.dateStyle = .long
        formatter.timeStyle = .short
        let when = formatter.string(from: p.date ?? fallbackDate)
        let quoted = p.plainText.components(separatedBy: "\n").map { "> " + $0 }.joined(separator: "\n")
        let bare = p.subject.replacingOccurrences(of: "^((re|r|fwd|fw|i|inoltro):\\s*)+", with: "", options: [.regularExpression, .caseInsensitive])
        switch kind {
        case .reply, .replyAll:
            let target = p.replyTo.isEmpty ? [p.from] : p.replyTo
            d.to = target.map(\.full).joined(separator: ", ")
            if kind == .replyAll {
                let mine = account.email.lowercased()
                let others = (p.to + p.cc).filter { $0.email.lowercased() != mine && !target.map(\.email).contains($0.email) }
                d.cc = others.map(\.full).joined(separator: ", ")
            }
            d.subject = "Re: " + bare
            d.quote = "\n\nIl \(when), \(p.from.display) ha scritto:\n\(quoted)"
            d.inReplyTo = p.messageID
            d.references = [p.references, p.messageID].filter { !$0.isEmpty }.joined(separator: " ")
            d.replyingToID = summaryID
        case .forward:
            d.subject = "Fwd: " + bare
            d.quote = "\n\n---------- Messaggio inoltrato ----------\nDa: \(p.from.full)\nData: \(when)\nOggetto: \(p.subject)\nA: \(p.to.map(\.full).joined(separator: ", "))\n\n\(p.plainText)"
            d.attachments = p.attachments.filter { !$0.isInline }.map { OutgoingAttachment(filename: $0.filename, mimeType: $0.mimeType, data: $0.data) }
        }
        d.body = d.quote
        applyDefaults(to: &d, isReply: true)
        drafts[d.id] = d
        return d.id
    }

    private func outgoing(_ draft: ComposeDraft, account: Account) throws -> OutgoingMessage {
        let to = MIMECoding.parseAddresses(draft.to)
        var m = OutgoingMessage(from: account.sender, to: to, subject: draft.subject, textBody: draft.body)
        if draft.isHTML {
            let html = draft.expandedHTML
            m.htmlBody = html
            m.textBody = HTMLMail.toPlain(html).trimmingCharacters(in: .whitespacesAndNewlines)
        } else if let sig = signature(id: draft.signatureID), sig.isHTML {
            // Testo semplice con una firma HTML (per esempio con il logo): si aggiunge la versione HTML.
            m.htmlBody = HTMLMail.render(plainBody: draft.body, signatureBlock: draft.insertedSignature, quote: draft.quote, signatureHTML: sig.html)
        }
        m.cc = MIMECoding.parseAddresses(draft.cc)
        m.bcc = MIMECoding.parseAddresses(draft.bcc)
        m.attachments = draft.attachments
        m.inReplyTo = draft.inReplyTo
        m.references = draft.references
        m.priority = draft.priority
        m.requestReadReceipt = draft.readReceipt
        return m
    }

    func send(_ draft: ComposeDraft) async throws {
        guard let account = account(draft.accountID) else { throw MailError("Account non trovato.") }
        let message = try outgoing(draft, account: account)
        guard !message.recipients.isEmpty else { throw MailError("Indica almeno un destinatario valido.") }
        let honored = try await provider(for: account).send(raw: message.build(), from: account.email, recipients: message.recipients,
                                                             deliveryReceipt: draft.deliveryReceipt)
        store.harvest(message.to + message.cc + message.bcc)
        contacts = store.contacts()
        if let id = draft.replyingToID { setFlag(.answered, on: true, ids: [id]) }
        if draft.readReceipt || draft.deliveryReceipt {
            store.track(TrackedMessage(id: message.messageID, accountID: account.id, subject: message.subject, sentAt: message.date,
                                       recipients: message.recipients, askedRead: draft.readReceipt, askedDelivery: draft.deliveryReceipt && honored))
            tracked = store.trackedMessages()
            if Bundle.main.bundleIdentifier != nil {
                UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound]) { _, _ in }
            }
        }
        drafts[draft.id] = nil
        if honored { say("Messaggio inviato.") }
        else { say("Messaggio inviato, ma questo server di posta non supporta la ricevuta di consegna.", error: true) }
        if let sent = folders(of: account.id).first(where: { $0.role == .sent }) { try? await syncFolder(sent) }
        // Se ci si è scritti da soli, il messaggio deve comparire subito in arrivo.
        if message.recipients.contains(where: { $0.lowercased() == account.email.lowercased() }),
           let inbox = folders(of: account.id).first(where: { $0.role == .inbox }) { try? await syncFolder(inbox) }
    }

    /// Il mittente del messaggio aperto ha chiesto una conferma di lettura a cui non abbiamo ancora risposto.
    var pendingReceipt: Bool {
        guard let o = opened, let target = o.parsed.receiptTo, account(o.summary.accountID) != nil else { return false }
        // Mai per i messaggi che hai scritto tu (Inviati, Bozze, o una copia mandata a te stesso).
        let mine = Set(accounts.map { $0.email.lowercased() })
        if mine.contains(target.email.lowercased()) || mine.contains(o.parsed.from.email.lowercased()) { return false }
        if let role = folder(o.summary.folderID)?.role, role == .sent || role == .drafts { return false }
        return !handledReceipts.contains(o.parsed.messageID.isEmpty ? o.summary.id : o.parsed.messageID)
    }

    func answerReceipt(send: Bool) {
        guard let o = opened, let account = account(o.summary.accountID) else { return }
        handledReceipts.insert(o.parsed.messageID.isEmpty ? o.summary.id : o.parsed.messageID)
        UserDefaults.standard.set(Array(handledReceipts.suffix(2000)), forKey: "handledReceipts")
        opened = o
        guard send, let receipt = ReadReceipt.build(for: o.parsed, from: account.sender) else { return }
        Task {
            do {
                _ = try await provider(for: account).send(raw: receipt.raw, from: account.email, recipients: [receipt.recipient], deliveryReceipt: false)
                say("Conferma di lettura inviata.")
            } catch { report(error) }
        }
    }

    func saveDraft(_ draft: ComposeDraft) async throws {
        guard let account = account(draft.accountID) else { throw MailError("Account non trovato.") }
        guard let folder = folders(of: account.id).first(where: { $0.role == .drafts }) else { throw MailError("Questo account non ha una cartella Bozze.") }
        try await provider(for: account).append(raw: try outgoing(draft, account: account).build(), to: folder, flags: [.draft, .seen], date: Date())
        drafts[draft.id] = nil
        say("Bozza salvata.")
        try? await syncFolder(folder)
    }

    // MARK: Calendario e contatti

    func save(event: CalendarEvent) { store.save(event: event); events = store.events() }
    func delete(event: CalendarEvent) { store.deleteEvent(id: event.id); events = store.events() }

    func importEvents(from data: Data) {
        let parsed = ICS.parse(String(decoding: data, as: UTF8.self))
        parsed.forEach { store.save(event: $0) }
        events = store.events()
        say(parsed.isEmpty ? "Nessun evento trovato nel file." : "\(parsed.count) eventi aggiunti al calendario.", error: parsed.isEmpty)
    }

    func save(contact: Contact) { store.save(contact: contact); contacts = store.contacts() }
    func delete(contact: Contact) { store.deleteContact(id: contact.id); contacts = store.contacts() }

    func importContacts(from data: Data) {
        let parsed = VCard.parse(String(decoding: data, as: UTF8.self))
        parsed.forEach { store.save(contact: $0) }
        contacts = store.contacts()
        say(parsed.isEmpty ? "Nessun contatto trovato nel file." : "\(parsed.count) contatti importati.", error: parsed.isEmpty)
    }

    // MARK: Backup

    private func repository() throws -> BackupRepository {
        if let repo, repo.root == backupRoot { return repo }
        let r = try BackupRepository(root: backupRoot)
        repo = r
        return r
    }

    func reloadSnapshots() {
        guard let repo = try? repository() else { snapshots = []; return }
        snapshots = repo.snapshots()
        archiveName = repo.manifest.name
        archiveCount = repo.uniqueCount()
        Task { [weak self] in
            // Indicizza ciò che manca (archivio appena collegato) e misura lo spazio, senza bloccare l'interfaccia.
            let (added, bytes) = await Task.detached { (repo.rebuildIndex(), repo.diskUsage()) }.value
            self?.archiveBytes = bytes
            if added > 0 { self?.archiveCount = repo.uniqueCount() }
        }
    }

    private func rememberRoots() {
        if ProcessInfo.processInfo.environment["INBOOOX_HOME"] == nil { UserDefaults.standard.set(archiveRoots, forKey: "archiveRoots") }
    }

    /// Passa a un altro archivio: una cartella nuova o un archivio Inbooox già esistente (anche da un altro Mac).
    func setBackupRoot(_ url: URL) {
        let existing = BackupRepository.looksLikeArchive(url)
        backupRoot = url
        UserDefaults.standard.set(url.path, forKey: "backupPath")
        if !archiveRoots.contains(url.path) { archiveRoots.append(url.path) }
        rememberRoots()
        repo = nil
        lastReport = nil
        reloadSnapshots()
        say(existing ? "Archivio \"\(archiveName)\" collegato: \(snapshots.count) snapshot disponibili." : "Nuovo archivio creato in \(url.lastPathComponent).")
    }

    func forgetArchive(_ path: String) {
        guard path != backupRoot.path else { return }
        archiveRoots.removeAll { $0 == path }
        rememberRoots()
    }

    func renameArchive(_ name: String) {
        let clean = name.trimmingCharacters(in: .whitespaces)
        guard !clean.isEmpty, let repo = try? repository() else { return }
        repo.rename(clean)
        archiveName = clean
    }

    func archiveEntries(search: String) async -> [SnapshotEntry] {
        guard let repo = try? repository() else { return [] }
        return await Task.detached { repo.searchAll(search) }.value
    }

    func verifyArchive() {
        guard !isVerifying, let repo = try? repository() else { return }
        isVerifying = true
        Task {
            let report = await Task.detached { repo.verify() }.value
            lastReport = report
            isVerifying = false
            archiveCount = repo.uniqueCount()
            if report.isHealthy { say("Archivio integro: \(report.objects) messaggi verificati, \(formatBytes(report.bytes)).") }
            else { say("Trovati problemi: \(report.corrupted.count) file danneggiati, \(report.missing) mancanti.", error: true) }
        }
    }

    /// Cartelle incluse di default in un backup: tutto tranne spam e cestino (e i doppioni di Gmail).
    func defaultBackupFolders() -> [MailFolder] {
        accounts.flatMap { a in
            folders(of: a.id).filter { f in
                if f.role == .spam || f.role == .trash { return false }
                if a.kind == .gmail, f.role == .starred || f.role == .archive { return false }
                return true
            }
        }
    }

    private func maybeAutoBackup() {
        let seconds: TimeInterval
        switch autoBackupInterval {
        case "daily": seconds = 86400
        case "weekly": seconds = 7 * 86400
        default: return
        }
        let last = UserDefaults.standard.object(forKey: "lastAutoBackup") as? Date ?? .distantPast
        guard !isBackingUp, !accounts.isEmpty, Date().timeIntervalSince(last) >= seconds else { return }
        let ids = defaultBackupFolders().map(\.id)
        guard !ids.isEmpty else { return }
        UserDefaults.standard.set(Date(), forKey: "lastAutoBackup")
        startBackup(BackupOptions(folderIDs: ids, note: "Backup automatico"), automatic: true)
    }

    private func pruneAutomaticSnapshots(_ repo: BackupRepository) {
        let automatic = repo.snapshots().filter { $0.isAutomatic == true }
        for old in automatic.dropFirst(autoBackupKeep) { _ = try? repo.delete(id: old.id) }
    }

    /// Salva nell'archivio la posta più vecchia di `before`. Sul server non viene tolto nulla.
    func archiveOldMail(folderIDs: Set<String>, before: Date, note: String) {
        guard backupTask == nil else { return }
        let sources = accounts.compactMap { a -> BackupSource? in
            let fs = folders(of: a.id).filter { folderIDs.contains($0.id) }
            return fs.isEmpty ? nil : BackupSource(provider: provider(for: a), folders: fs)
        }
        guard !sources.isEmpty else { return say("Scegli almeno una cartella.", error: true) }
        backupProgress = BackupProgress(folder: "Preparazione…", done: 0, total: 0, downloaded: 0, failed: 0)
        backupTask = Task {
            defer { backupProgress = nil; backupTask = nil; reloadSnapshots() }
            do {
                let repo = try repository()
                let info = try await ArchiveEngine.archive(repo: repo, sources: sources, before: before, note: note) { p in
                    Task { @MainActor [weak self] in if self?.backupTask != nil { self?.backupProgress = p } }
                }
                say("Archiviati \(info.messageCount) messaggi. Restano anche sul server: ne hai una doppia copia.")
            } catch is CancellationError {
                say("Archiviazione interrotta. La posta sul server non è stata toccata.")
            } catch { report(error) }
        }
    }

    var isBackingUp: Bool { backupProgress != nil }

    func startBackup(_ options: BackupOptions, automatic: Bool = false) {
        guard backupTask == nil else { return }
        let chosen = Set(options.folderIDs)
        let sources = accounts.compactMap { a -> BackupSource? in
            let fs = folders(of: a.id).filter { chosen.contains($0.id) }
            return fs.isEmpty ? nil : BackupSource(provider: provider(for: a), folders: fs)
        }
        guard !sources.isEmpty else { return say("Scegli almeno una cartella.", error: true) }
        backupProgress = BackupProgress(folder: "Preparazione…", done: 0, total: 0, downloaded: 0, failed: 0)
        backupTask = Task {
            defer { backupProgress = nil; backupTask = nil; reloadSnapshots() }
            do {
                let repo = try repository()
                let info = try await BackupEngine.run(repo: repo, sources: sources, options: options, automatic: automatic) { p in
                    Task { @MainActor [weak self] in if self?.backupTask != nil { self?.backupProgress = p } }
                }
                if automatic { pruneAutomaticSnapshots(repo) }
                var text = "Backup completato: \(info.messageCount) messaggi, \(info.newObjects) nuovi."
                if info.failed > 0 { text += " \(info.failed) non scaricati." }
                say(text, error: info.failed > 0)
            } catch is CancellationError {
                say("Backup annullato. I messaggi già scaricati restano nell'archivio.")
            } catch {
                report(error)
            }
        }
    }

    func cancelBackup() { backupTask?.cancel() }

    func loadSnapshot(_ id: String) async -> Snapshot? {
        guard let repo = try? repository() else { return nil }
        return await Task.detached { try? repo.load(id: id) }.value
    }

    func snapshotMessage(_ entry: SnapshotEntry) -> ParsedMessage? {
        guard let data = try? repository().data(sha: entry.sha256) else { return nil }
        return ParsedMessage(raw: data)
    }

    func deleteSnapshot(_ info: SnapshotInfo) {
        do {
            let freed = try repository().delete(id: info.id)
            say("Snapshot eliminato, liberati \(formatBytes(freed)).")
        } catch { report(error) }
        reloadSnapshots()
    }

    /// Voci dello snapshot che oggi sul server non ci sono più.
    func missingOnServer(_ all: [SnapshotEntry]) async throws -> Set<String> {
        var missing = Set<String>()
        for (_, entries) in Dictionary(grouping: all, by: \.folderKey) {
            guard let first = entries.first,
                  let account = account(first.accountID) ?? accounts.first(where: { $0.email.lowercased() == first.accountEmail.lowercased() }) else { continue }
            guard let folder = folders(of: account.id).first(where: { $0.path == first.folderPath }) else {
                missing.formUnion(entries.map(\.id))
                continue
            }
            let ids = Set(entries.map(\.messageID).filter { !$0.isEmpty })
            let present = try await provider(for: account).existingMessageIDs(folder: folder, among: ids)
            missing.formUnion(entries.filter { !$0.messageID.isEmpty && !present.contains($0.messageID) }.map(\.id))
        }
        return missing
    }

    func restore(_ entries: [SnapshotEntry], to account: Account, folder: MailFolder?, skipExisting: Bool) async {
        guard restoreProgress == nil else { return }
        restoreProgress = (0, entries.count)
        defer { restoreProgress = nil }
        do {
            let repo = try repository()
            let report = try await RestoreEngine.restore(repo: repo, entries: entries, provider: provider(for: account), targetFolder: folder,
                                                         skipExisting: skipExisting) { done, total in
                Task { @MainActor [weak self] in if self?.restoreProgress != nil { self?.restoreProgress = (done, total) } }
            }
            var text = "Ripristinati \(report.restored) messaggi"
            if report.skipped > 0 { text += ", \(report.skipped) già presenti" }
            if report.failed > 0 { text += ", \(report.failed) non riusciti (\(report.errors.first ?? ""))" }
            say(text + ".", error: report.failed > 0)
            await sync(account)
        } catch {
            report(error)
        }
    }

    func exportEntries(_ entries: [SnapshotEntry], asMbox: Bool, to url: URL) {
        do {
            let repo = try repository()
            if asMbox { try repo.exportMbox(entries: entries, to: url) } else { try repo.exportEML(entries: entries, to: url) }
            say("Esportati \(entries.count) messaggi.")
        } catch { report(error) }
    }

    /// Porta nella timeline gli snapshot di un altro archivio Inbooox.
    func importArchive(from url: URL) {
        guard backupTask == nil else { return }
        guard BackupRepository.looksLikeArchive(url) else {
            return say("Questa cartella non è un archivio Inbooox (mancano le cartelle snapshots e objects).", error: true)
        }
        backupProgress = BackupProgress(folder: "Importo l'archivio…", done: 0, total: 0, downloaded: 0, failed: 0)
        backupTask = Task {
            defer { backupProgress = nil; backupTask = nil; reloadSnapshots() }
            do {
                let repo = try repository()
                let result = try await Task.detached {
                    let other = try BackupRepository(root: url)
                    return try repo.importArchive(from: other) { done, total in
                        Task { @MainActor [weak self] in
                            self?.backupProgress = BackupProgress(folder: "Importo gli snapshot", done: done, total: total, downloaded: 0, failed: 0)
                        }
                    }
                }.value
                if result.snapshots == 0 { say("Nessun backup nuovo: quelli di questo archivio sono già nella timeline.") }
                else {
                    say("Importati \(result.snapshots) backup (\(result.newObjects) messaggi nuovi)"
                        + (result.skipped > 0 ? "; \(result.skipped) messaggi danneggiati saltati." : "."), error: result.skipped > 0)
                }
            } catch { report(error) }
        }
    }

    func importMail(from urls: [URL]) {
        do {
            var raws: [Data] = []
            for url in urls {
                let data = try Data(contentsOf: url)
                if url.pathExtension.lowercased() == "eml" { raws.append(data) } else { raws += BackupRepository.splitMbox(data) }
            }
            guard !raws.isEmpty else { return say("Nessun messaggio trovato nei file scelti.", error: true) }
            let label = urls.count == 1 ? urls[0].deletingPathExtension().lastPathComponent : "Posta importata"
            let info = try repository().importMessages(raws, label: label, note: "Importato da \(urls.count == 1 ? urls[0].lastPathComponent : "\(urls.count) file")")
            say("Importati \(info.messageCount) messaggi nell'archivio.")
        } catch { report(error) }
        reloadSnapshots()
    }
}

func formatBytes(_ n: Int) -> String {
    ByteCountFormatter.string(fromByteCount: Int64(n), countStyle: .file)
}
