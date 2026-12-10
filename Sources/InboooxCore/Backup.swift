import Foundation
import CryptoKit

// MARK: - Modello

/// Cosa includere in un backup.
public struct BackupOptions: Codable, Hashable, Sendable {
    public var folderIDs: [String]
    public var since: Date?
    public var before: Date?
    public var onlyFlagged: Bool
    public var onlyUnread: Bool
    /// Salta i messaggi più grandi di questa dimensione; `nil` = nessun limite.
    public var maxSizeMB: Int?
    public var note: String

    public init(folderIDs: [String] = [], since: Date? = nil, before: Date? = nil, onlyFlagged: Bool = false,
                onlyUnread: Bool = false, maxSizeMB: Int? = nil, note: String = "") {
        self.folderIDs = folderIDs; self.since = since; self.before = before
        self.onlyFlagged = onlyFlagged; self.onlyUnread = onlyUnread; self.maxSizeMB = maxSizeMB; self.note = note
    }
}

/// Un messaggio com'era al momento dello snapshot: dove stava, con quali contrassegni.
public struct SnapshotEntry: Codable, Identifiable, Hashable, Sendable {
    public var accountID: String
    public var accountEmail: String
    public var accountName: String
    public var folderPath: String
    public var folderName: String
    public var folderRole: FolderRole
    public var remoteKey: String
    public var messageID: String
    public var subject: String
    public var fromName: String
    public var fromEmail: String
    public var date: Date
    public var flags: MessageFlags
    public var size: Int
    public var sha256: String
    public var hasAttachments: Bool
    /// Identificativo sul server al momento del backup (serve per l'archiviazione).
    public var remoteID: String? = nil

    public var id: String { accountID + "|" + folderPath + "|" + remoteKey }
    public var folderKey: String { accountID + "|" + folderPath }
}

public struct SnapshotInfo: Codable, Identifiable, Hashable, Sendable {
    public var id: String
    public var createdAt: Date
    public var note: String
    public var messageCount: Int
    /// Messaggi scaricati per la prima volta in questo snapshot (gli altri erano già nell'archivio).
    public var newObjects: Int
    public var bytesAdded: Int
    public var totalBytes: Int
    public var accounts: [String]
    public var folderCount: Int
    public var skipped: Int
    public var failed: Int
    public var warnings: [String]
    public var isImport: Bool
    public var summary: String
    public var isAutomatic: Bool? = nil
    /// Snapshot creato archiviando posta vecchia (i messaggi restano anche sul server).
    public var isArchival: Bool? = nil
    /// Nome dell'archivio da cui lo snapshot è stato importato (nil = creato qui).
    public var importedFrom: String? = nil
}

/// Carta d'identità di un archivio: permette di riconoscerlo e ricollegarlo da un'altra installazione.
public struct ArchiveManifest: Codable, Sendable {
    public var id: String
    public var name: String
    public var createdAt: Date
}

public struct ArchiveReport: Sendable {
    public var objects = 0
    public var bytes = 0
    public var snapshots = 0
    public var corrupted: [String] = []
    /// Messaggi citati da uno snapshot ma assenti su disco.
    public var missing = 0
    public var reindexed = 0
    public var isHealthy: Bool { corrupted.isEmpty && missing == 0 }
}

public struct Snapshot: Codable, Sendable {
    public var info: SnapshotInfo
    public var options: BackupOptions
    public var entries: [SnapshotEntry]
}

struct IndexRecord: Codable {
    var sha: String
    var messageID: String
    var subject: String
    var fromName: String
    var fromEmail: String
    var date: Date
    var size: Int
    var hasAttachments: Bool
}

// MARK: - Archivio su disco

/// Cartella di backup. I messaggi sono file `.eml` indirizzati per contenuto (SHA-256):
/// uno stesso messaggio presente in più snapshot occupa spazio una volta sola.
public final class BackupRepository: @unchecked Sendable {
    public let root: URL
    private let fm = FileManager.default
    private let lock = NSLock()
    private let search: SQLiteDB?
    public private(set) var manifest: ArchiveManifest

    public init(root: URL) throws {
        self.root = root
        try fm.createDirectory(at: root.appendingPathComponent("objects"), withIntermediateDirectories: true)
        try fm.createDirectory(at: root.appendingPathComponent("snapshots"), withIntermediateDirectories: true)
        let manifestURL = root.appendingPathComponent("archive.json")
        if let data = try? Data(contentsOf: manifestURL), let m = try? Self.decoder().decode(ArchiveManifest.self, from: data) {
            manifest = m
        } else {
            manifest = ArchiveManifest(id: UUID().uuidString, name: "Archivio Inbooox", createdAt: Date())
            try? Self.encoder().encode(manifest).write(to: manifestURL, options: .atomic)
        }
        search = try? SQLiteDB(path: root.appendingPathComponent("search.sqlite").path)
        try? search?.execute("PRAGMA synchronous=NORMAL")
        try? search?.execute("CREATE TABLE IF NOT EXISTS messages (sha TEXT PRIMARY KEY, entry TEXT NOT NULL, subject TEXT NOT NULL, sender TEXT NOT NULL, recipients TEXT NOT NULL, body TEXT NOT NULL, date REAL NOT NULL)")
    }

    /// Una cartella è un archivio Inbooox se contiene `snapshots` e `objects`.
    public static func looksLikeArchive(_ url: URL) -> Bool {
        var isDir: ObjCBool = false
        let fm = FileManager.default
        return fm.fileExists(atPath: url.appendingPathComponent("snapshots").path, isDirectory: &isDir) && isDir.boolValue
            && fm.fileExists(atPath: url.appendingPathComponent("objects").path, isDirectory: &isDir) && isDir.boolValue
    }

    public func rename(_ name: String) {
        manifest.name = name
        try? Self.encoder().encode(manifest).write(to: root.appendingPathComponent("archive.json"), options: .atomic)
    }

    // MARK: Indice di ricerca

    func indexedSHAs() -> Set<String> {
        Set(((try? search?.query("SELECT sha FROM messages")) ?? []).map { $0["sha"].string })
    }

    /// Registra un messaggio nell'indice. Senza `parsed` aggiorna solo posizione e contrassegni.
    func index(_ entry: SnapshotEntry, parsed: ParsedMessage?) {
        guard let search, let data = try? Self.encoder().encode(entry), let json = String(data: data, encoding: .utf8) else { return }
        if let p = parsed {
            try? search.execute("""
                INSERT INTO messages (sha, entry, subject, sender, recipients, body, date) VALUES (?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT(sha) DO UPDATE SET entry = excluded.entry, subject = excluded.subject, sender = excluded.sender,
                recipients = excluded.recipients, body = excluded.body, date = excluded.date
                """, [.text(entry.sha256), .text(json), .text(p.subject), .text(p.from.full),
                      .text((p.to + p.cc).map(\.full).joined(separator: ", ")), .text(String(p.plainText.prefix(30000))), SQLValue(entry.date)])
        } else {
            try? search.execute("UPDATE messages SET entry = ? WHERE sha = ?", [.text(json), .text(entry.sha256)])
        }
    }

    /// Tutti i messaggi dell'archivio (uno per contenuto), opzionalmente filtrati sul testo completo.
    public func searchAll(_ text: String = "", limit: Int = 5000) -> [SnapshotEntry] {
        guard let search else { return [] }
        let q = text.trimmingCharacters(in: .whitespaces)
        var sql = "SELECT entry FROM messages"
        var params: [SQLValue] = []
        if !q.isEmpty {
            let like = SQLValue.text("%" + q.replacingOccurrences(of: "%", with: "") + "%")
            sql += " WHERE subject LIKE ? OR sender LIKE ? OR recipients LIKE ? OR body LIKE ?"
            params = [like, like, like, like]
        }
        params.append(SQLValue(limit))
        return ((try? search.query(sql + " ORDER BY date DESC LIMIT ?", params)) ?? [])
            .compactMap { try? Self.decoder().decode(SnapshotEntry.self, from: Data($0["entry"].string.utf8)) }
    }

    public func uniqueCount() -> Int {
        ((try? search?.query("SELECT COUNT(*) AS n FROM messages")) ?? []).first?["n"].int ?? 0
    }

    /// Indicizza i messaggi che ancora non lo sono (archivio appena collegato o creato da una versione precedente).
    @discardableResult
    public func rebuildIndex() -> Int {
        var known = indexedSHAs()
        var added = 0
        for info in snapshots() {
            guard let snapshot = try? load(id: info.id) else { continue }
            for e in snapshot.entries where !known.contains(e.sha256) {
                guard let raw = try? Data(contentsOf: objectURL(e.sha256)) else { continue }
                index(e, parsed: ParsedMessage(raw: raw))
                known.insert(e.sha256)
                added += 1
            }
        }
        return added
    }

    /// Controlla ogni file dell'archivio e ripara l'indice di ricerca.
    public func verify(progress: (Int) -> Void = { _ in }) -> ArchiveReport {
        var report = ArchiveReport()
        var present = Set<String>()
        for dir in (try? fm.contentsOfDirectory(at: root.appendingPathComponent("objects"), includingPropertiesForKeys: nil)) ?? [] {
            for file in (try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil)) ?? [] where file.pathExtension == "eml" {
                let sha = file.deletingPathExtension().lastPathComponent
                guard let data = try? Data(contentsOf: file) else { report.corrupted.append(sha); continue }
                report.objects += 1
                report.bytes += data.count
                if Self.sha256(data) == sha { present.insert(sha) } else { report.corrupted.append(sha) }
                if report.objects % 50 == 0 { progress(report.objects) }
            }
        }
        var referenced = Set<String>()
        let infos = snapshots()
        report.snapshots = infos.count
        for info in infos { for e in (try? load(id: info.id).entries) ?? [] { referenced.insert(e.sha256) } }
        report.missing = referenced.subtracting(present).count
        report.reindexed = rebuildIndex()
        return report
    }

    public func diskUsage() -> Int {
        var total = 0
        if let e = fm.enumerator(at: root.appendingPathComponent("objects"), includingPropertiesForKeys: [.fileSizeKey]) {
            for case let url as URL in e { total += (try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0 }
        }
        return total
    }

    private static func encoder() -> JSONEncoder {
        let e = JSONEncoder(); e.dateEncodingStrategy = .iso8601; e.outputFormatting = [.sortedKeys]; return e
    }
    private static func decoder() -> JSONDecoder {
        let d = JSONDecoder(); d.dateDecodingStrategy = .iso8601; return d
    }

    public static func sha256(_ data: Data) -> String {
        SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
    }

    func objectURL(_ sha: String) -> URL {
        root.appendingPathComponent("objects").appendingPathComponent(String(sha.prefix(2))).appendingPathComponent(sha + ".eml")
    }

    public func has(sha: String) -> Bool { fm.fileExists(atPath: objectURL(sha).path) }

    public func store(_ raw: Data) throws -> (sha: String, isNew: Bool) {
        let sha = Self.sha256(raw)
        let url = objectURL(sha)
        if fm.fileExists(atPath: url.path) { return (sha, false) }
        try fm.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try raw.write(to: url, options: .atomic)
        return (sha, true)
    }

    public func data(sha: String) throws -> Data {
        let data = try Data(contentsOf: objectURL(sha))
        guard Self.sha256(data) == sha else { throw MailError("Il file di backup \(sha.prefix(12))… è danneggiato.") }
        return data
    }

    private var indexURL: URL { root.appendingPathComponent("index.json") }

    func loadIndex() -> [String: IndexRecord] {
        lock.lock(); defer { lock.unlock() }
        guard let data = try? Data(contentsOf: indexURL) else { return [:] }
        return (try? Self.decoder().decode([String: IndexRecord].self, from: data)) ?? [:]
    }

    func saveIndex(_ index: [String: IndexRecord]) {
        lock.lock(); defer { lock.unlock() }
        if let data = try? Self.encoder().encode(index) { try? data.write(to: indexURL, options: .atomic) }
    }

    private func snapshotURL(_ id: String, info: Bool) -> URL {
        root.appendingPathComponent("snapshots").appendingPathComponent(id + (info ? ".info.json" : ".json"))
    }

    public func save(_ snapshot: Snapshot) throws {
        try Self.encoder().encode(snapshot).write(to: snapshotURL(snapshot.info.id, info: false), options: .atomic)
        try Self.encoder().encode(snapshot.info).write(to: snapshotURL(snapshot.info.id, info: true), options: .atomic)
    }

    public func snapshots() -> [SnapshotInfo] {
        let files = (try? fm.contentsOfDirectory(at: root.appendingPathComponent("snapshots"), includingPropertiesForKeys: nil)) ?? []
        return files.filter { $0.lastPathComponent.hasSuffix(".info.json") }
            .compactMap { try? Self.decoder().decode(SnapshotInfo.self, from: Data(contentsOf: $0)) }
            .sorted { $0.createdAt > $1.createdAt }
    }

    public func load(id: String) throws -> Snapshot {
        try Self.decoder().decode(Snapshot.self, from: Data(contentsOf: snapshotURL(id, info: false)))
    }

    /// Elimina uno snapshot e i messaggi che nessun altro snapshot usa più. Restituisce i byte liberati.
    @discardableResult
    public func delete(id: String) throws -> Int {
        try? fm.removeItem(at: snapshotURL(id, info: false))
        try? fm.removeItem(at: snapshotURL(id, info: true))
        var referenced = Set<String>()
        for info in snapshots() { for e in try load(id: info.id).entries { referenced.insert(e.sha256) } }
        var freed = 0
        let objects = root.appendingPathComponent("objects")
        for dir in (try? fm.contentsOfDirectory(at: objects, includingPropertiesForKeys: nil)) ?? [] {
            for file in (try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: [.fileSizeKey])) ?? [] {
                let sha = file.deletingPathExtension().lastPathComponent
                guard !referenced.contains(sha) else { continue }
                freed += (try? file.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0
                try? fm.removeItem(at: file)
            }
        }
        saveIndex(loadIndex().filter { referenced.contains($0.value.sha) })
        for sha in indexedSHAs() where !referenced.contains(sha) { try? search?.execute("DELETE FROM messages WHERE sha = ?", [.text(sha)]) }
        return freed
    }

    // MARK: Export e import

    static func safeName(_ s: String) -> String {
        let cleaned = s.components(separatedBy: CharacterSet(charactersIn: "/\\:*?\"<>|\n\r\t")).joined(separator: " ")
            .trimmingCharacters(in: .whitespaces)
        return cleaned.isEmpty ? "senza oggetto" : String(cleaned.prefix(80))
    }

    /// Scrive ogni messaggio come file `.eml`, in sottocartelle account/cartella.
    @discardableResult
    public func exportEML(entries: [SnapshotEntry], to directory: URL) throws -> Int {
        let day = DateFormatter()
        day.dateFormat = "yyyy-MM-dd HHmm"
        var written = 0
        for e in entries {
            let dir = directory.appendingPathComponent(Self.safeName(e.accountEmail)).appendingPathComponent(Self.safeName(e.folderName))
            try fm.createDirectory(at: dir, withIntermediateDirectories: true)
            let name = "\(day.string(from: e.date)) \(Self.safeName(e.subject)) [\(e.sha256.prefix(6))].eml"
            try data(sha: e.sha256).write(to: dir.appendingPathComponent(name))
            written += 1
        }
        return written
    }

    public func exportMbox(entries: [SnapshotEntry], to file: URL) throws {
        let stamp = DateFormatter()
        stamp.locale = Locale(identifier: "en_US_POSIX")
        stamp.timeZone = TimeZone(secondsFromGMT: 0)
        stamp.dateFormat = "EEE MMM dd HH:mm:ss yyyy"
        fm.createFile(atPath: file.path, contents: nil)
        let handle = try FileHandle(forWritingTo: file)
        defer { try? handle.close() }
        for e in entries {
            let raw = try data(sha: e.sha256)
            var text = Data("From \(e.fromEmail.isEmpty ? "MAILER-DAEMON" : e.fromEmail) \(stamp.string(from: e.date))\n".utf8)
            var lines = raw.split(separator: 10, omittingEmptySubsequences: false)
            if lines.last?.isEmpty == true { lines.removeLast() }
            for var line in lines {
                if line.last == 13 { line = line.dropLast() }
                var probe = line
                while probe.first == 62 { probe = probe.dropFirst() }
                if probe.starts(with: Data("From ".utf8)) { text.append(62) }
                text.append(contentsOf: line)
                text.append(10)
            }
            text.append(10)
            try handle.write(contentsOf: text)
        }
    }

    public static func splitMbox(_ data: Data) -> [Data] {
        var messages: [Data] = []
        var current: Data?
        let marker = Data("From ".utf8)
        // Ogni messaggio in un mbox è seguito da una riga vuota di separazione: va tolta.
        func finish() {
            guard var c = current, !c.isEmpty else { return }
            if c.count >= 4, c.suffix(4) == Data([13, 10, 13, 10]) { c.removeLast(2) }
            messages.append(c)
        }
        for var line in data.split(separator: 10, omittingEmptySubsequences: false) {
            if line.last == 13 { line = line.dropLast() }
            if line.starts(with: marker) {
                finish()
                current = Data()
                continue
            }
            guard current != nil else { continue }
            var probe = line
            while probe.first == 62 { probe = probe.dropFirst() }
            if probe.starts(with: marker) { line = line.dropFirst() }
            current!.append(contentsOf: line)
            current!.append(contentsOf: [13, 10])
        }
        // L'ultima riga del file è vuota per via del newline finale: non fa parte del messaggio.
        if var c = current, c.count >= 2, c.suffix(2) == Data([13, 10]) { c.removeLast(2); current = c }
        finish()
        return messages
    }

    static func newID(_ date: Date) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyyMMdd-HHmmss"
        return f.string(from: date) + "-" + UUID().uuidString.prefix(4).lowercased()
    }

    /// Porta in questo archivio gli snapshot di un altro archivio Inbooox (un altro disco, un altro computer, la versione Windows).
    /// Ogni messaggio viene verificato prima di essere copiato; gli snapshot già presenti vengono saltati.
    public func importArchive(from other: BackupRepository, progress: (Int, Int) -> Void = { _, _ in }) throws -> (snapshots: Int, newObjects: Int, skipped: Int) {
        guard other.manifest.id != manifest.id || other.root.standardizedFileURL != root.standardizedFileURL else {
            throw MailError("È lo stesso archivio che stai già usando.")
        }
        let existing = Set(snapshots().map(\.id))
        let incoming = other.snapshots().filter { !existing.contains($0.id) }
        var copiedSnapshots = 0, newObjects = 0, failed = 0
        for (i, info) in incoming.enumerated() {
            progress(i, incoming.count)
            var snapshot = try other.load(id: info.id)
            var kept: [SnapshotEntry] = []
            for e in snapshot.entries {
                if has(sha: e.sha256) { kept.append(e); continue }
                guard let raw = try? other.data(sha: e.sha256) else { failed += 1; continue }
                if try store(raw).isNew { newObjects += 1 }
                index(e, parsed: ParsedMessage(raw: raw))
                kept.append(e)
            }
            snapshot.entries = kept
            snapshot.info.messageCount = kept.count
            if snapshot.info.importedFrom == nil { snapshot.info.importedFrom = other.manifest.name }
            if kept.count < info.messageCount { snapshot.info.warnings.append("\(info.messageCount - kept.count) messaggi danneggiati nell'archivio di origine non sono stati copiati.") }
            try save(snapshot)
            copiedSnapshots += 1
        }
        progress(incoming.count, incoming.count)
        return (copiedSnapshots, newObjects, failed)
    }

    /// Porta vecchia posta (file `.eml` o `.mbox`) dentro l'archivio come snapshot a sé.
    public func importMessages(_ raws: [Data], label: String, note: String) throws -> SnapshotInfo {
        var entries: [SnapshotEntry] = []
        var newObjects = 0, bytesAdded = 0, total = 0
        for raw in raws where !raw.isEmpty {
            let stored = try store(raw)
            if stored.isNew { newObjects += 1; bytesAdded += raw.count }
            total += raw.count
            let p = ParsedMessage(raw: raw)
            let entry = SnapshotEntry(accountID: "import", accountEmail: "Importati", accountName: "Importati", folderPath: label,
                                      folderName: label, folderRole: .other, remoteKey: "import|" + stored.sha, messageID: p.messageID,
                                      subject: p.subject, fromName: p.from.name, fromEmail: p.from.email, date: p.date ?? Date(),
                                      flags: .seen, size: raw.count, sha256: stored.sha, hasAttachments: p.hasRealAttachments)
            entries.append(entry)
            index(entry, parsed: p)
        }
        let now = Date()
        let info = SnapshotInfo(id: Self.newID(now), createdAt: now, note: note, messageCount: entries.count, newObjects: newObjects,
                                bytesAdded: bytesAdded, totalBytes: total, accounts: ["Importati"], folderCount: 1, skipped: 0, failed: 0,
                                warnings: [], isImport: true, summary: "Importazione da file")
        try save(Snapshot(info: info, options: BackupOptions(note: note), entries: entries))
        return info
    }
}

// MARK: - Backup

public struct BackupProgress: Sendable {
    public var folder: String
    public var done: Int
    public var total: Int
    public var downloaded: Int
    public var failed: Int
    public init(folder: String, done: Int, total: Int, downloaded: Int, failed: Int) {
        self.folder = folder; self.done = done; self.total = total; self.downloaded = downloaded; self.failed = failed
    }
}

public struct BackupSource: Sendable {
    public var provider: MailProvider
    public var folders: [MailFolder]
    public init(provider: MailProvider, folders: [MailFolder]) { self.provider = provider; self.folders = folders }
}

public enum BackupEngine {
    static func describe(_ o: BackupOptions) -> String {
        let day = DateFormatter()
        day.dateStyle = .medium
        day.locale = Locale(identifier: "it_IT")
        var bits: [String] = []
        if let s = o.since { bits.append("dal \(day.string(from: s))") }
        if let b = o.before { bits.append("fino al \(day.string(from: b))") }
        if o.onlyFlagged { bits.append("solo speciali") }
        if o.onlyUnread { bits.append("solo non letti") }
        if let m = o.maxSizeMB { bits.append("max \(m) MB per messaggio") }
        return bits.isEmpty ? "Tutti i messaggi delle cartelle scelte" : bits.joined(separator: ", ")
    }

    /// Crea uno snapshot: scarica solo i messaggi non ancora presenti nell'archivio.
    public static func run(repo: BackupRepository, sources: [BackupSource], options: BackupOptions, automatic: Bool = false,
                           archival: Bool = false, progress: @escaping @Sendable (BackupProgress) -> Void) async throws -> SnapshotInfo {
        var index = repo.loadIndex()
        var searchable = repo.indexedSHAs()
        var entries: [SnapshotEntry] = []
        var warnings: [String] = []
        var newObjects = 0, bytesAdded = 0, totalBytes = 0, skipped = 0, failed = 0, folderCount = 0
        let query = FetchQuery(since: options.since, before: options.before, flaggedOnly: options.onlyFlagged, unreadOnly: options.onlyUnread)
        let sizeLimit = options.maxSizeMB.map { $0 * 1_048_576 }
        defer { repo.saveIndex(index) }

        for source in sources {
            let account = source.provider.account
            for folder in source.folders {
                try Task.checkCancellation()
                progress(BackupProgress(folder: "\(account.name) › \(folder.name)", done: 0, total: 0, downloaded: newObjects, failed: failed))
                let refs: [MessageRef]
                let states: [String: MessageState]
                do {
                    refs = try await source.provider.listRefs(folder: folder, query: query)
                    states = try await source.provider.fetchStates(folder: folder, remoteIDs: refs.map(\.remoteID))
                } catch is CancellationError {
                    throw CancellationError()
                } catch {
                    warnings.append("\(account.name) › \(folder.name): \(error.localizedDescription)")
                    continue
                }
                folderCount += 1
                for (n, ref) in refs.enumerated() {
                    try Task.checkCancellation()
                    let state = states[ref.remoteID] ?? MessageState(flags: [], size: 0)
                    if let sizeLimit, state.size > sizeLimit { skipped += 1; continue }
                    var record = index[ref.remoteKey]
                    var parsedNow: ParsedMessage?
                    if record == nil || !repo.has(sha: record!.sha) {
                        do {
                            let raw = try await source.provider.fetchRaw(folder: folder, remoteID: ref.remoteID)
                            let stored = try repo.store(raw)
                            if stored.isNew { newObjects += 1; bytesAdded += raw.count }
                            let p = ParsedMessage(raw: raw)
                            parsedNow = p
                            record = IndexRecord(sha: stored.sha, messageID: p.messageID, subject: p.subject, fromName: p.from.name,
                                                 fromEmail: p.from.email, date: p.date ?? Date(), size: raw.count, hasAttachments: p.hasRealAttachments)
                            index[ref.remoteKey] = record
                            if newObjects % 200 == 0 { repo.saveIndex(index) }
                        } catch is CancellationError {
                            throw CancellationError()
                        } catch {
                            failed += 1
                            if warnings.count < 20 { warnings.append("\(folder.name): \(error.localizedDescription)") }
                            continue
                        }
                    }
                    guard let r = record else { continue }
                    totalBytes += r.size
                    let entry = SnapshotEntry(accountID: account.id, accountEmail: account.email, accountName: account.name,
                                              folderPath: folder.path, folderName: folder.name, folderRole: folder.role, remoteKey: ref.remoteKey,
                                              messageID: r.messageID, subject: r.subject, fromName: r.fromName, fromEmail: r.fromEmail, date: r.date,
                                              flags: state.flags, size: r.size, sha256: r.sha, hasAttachments: r.hasAttachments, remoteID: ref.remoteID)
                    entries.append(entry)
                    if parsedNow == nil, !searchable.contains(r.sha), let raw = try? repo.data(sha: r.sha) { parsedNow = ParsedMessage(raw: raw) }
                    repo.index(entry, parsed: parsedNow)
                    searchable.insert(r.sha)
                    if n % 5 == 0 || n == refs.count - 1 {
                        progress(BackupProgress(folder: "\(account.name) › \(folder.name)", done: n + 1, total: refs.count, downloaded: newObjects, failed: failed))
                    }
                }
            }
        }
        if entries.isEmpty, !warnings.isEmpty { throw MailError("Backup non riuscito: \(warnings[0])") }
        let now = Date()
        let info = SnapshotInfo(id: BackupRepository.newID(now), createdAt: now, note: options.note, messageCount: entries.count,
                                newObjects: newObjects, bytesAdded: bytesAdded, totalBytes: totalBytes,
                                accounts: sources.map { $0.provider.account.name }, folderCount: folderCount, skipped: skipped, failed: failed,
                                warnings: warnings, isImport: false, summary: describe(options), isAutomatic: automatic, isArchival: archival)
        try repo.save(Snapshot(info: info, options: options, entries: entries))
        return info
    }
}

// MARK: - Archiviazione della posta vecchia

public enum ArchiveEngine {
    /// Salva nell'archivio la posta precedente a `before`. Il server non viene mai toccato:
    /// i messaggi restano anche lì, così esiste sempre una doppia copia.
    public static func archive(repo: BackupRepository, sources: [BackupSource], before: Date, note: String,
                               progress: @escaping @Sendable (BackupProgress) -> Void) async throws -> SnapshotInfo {
        let safe = sources.map { BackupSource(provider: $0.provider, folders: $0.folders.filter { $0.role != .trash && $0.role != .spam && $0.role != .drafts }) }
        return try await BackupEngine.run(repo: repo, sources: safe, options: BackupOptions(before: before, note: note), archival: true, progress: progress)
    }
}

// MARK: - Restore

public struct RestoreReport: Sendable {
    public var restored = 0
    public var skipped = 0
    public var failed = 0
    public var errors: [String] = []
}

public enum RestoreEngine {
    /// Dove rimettere un messaggio: stessa cartella, poi stesso ruolo, poi stesso nome; se manca, la crea.
    static func destination(for entry: SnapshotEntry, provider: MailProvider, folders: inout [MailFolder]) async throws -> MailFolder {
        let sameAccount = provider.account.email.lowercased() == entry.accountEmail.lowercased()
        if sameAccount, let f = folders.first(where: { $0.path == entry.folderPath }) { return f }
        if entry.folderRole != .other, let f = folders.first(where: { $0.role == entry.folderRole }) { return f }
        if let f = folders.first(where: { $0.name.lowercased() == entry.folderName.lowercased() }) { return f }
        let created = try await provider.createFolder(named: entry.folderName)
        folders.append(created)
        return created
    }

    /// Ripristina i messaggi scelti su un account.
    /// - Parameters:
    ///   - targetFolder: se indicata, tutto finisce lì; altrimenti ogni messaggio torna nella cartella che aveva nello snapshot.
    ///   - skipExisting: non ricarica i messaggi che sul server ci sono già (confronto per Message-ID).
    public static func restore(repo: BackupRepository, entries: [SnapshotEntry], provider: MailProvider, targetFolder: MailFolder?,
                               skipExisting: Bool, progress: @escaping @Sendable (Int, Int) -> Void) async throws -> RestoreReport {
        var report = RestoreReport()
        var folders = try await provider.listFolders()
        var groups: [String: (folder: MailFolder, entries: [SnapshotEntry])] = [:]
        for e in entries {
            let dest: MailFolder
            if let targetFolder { dest = targetFolder } else { dest = try await destination(for: e, provider: provider, folders: &folders) }
            groups[dest.id, default: (dest, [])].entries.append(e)
        }
        var done = 0
        for group in groups.values.sorted(by: { $0.folder.name < $1.folder.name }) {
            var existing = Set<String>()
            if skipExisting {
                existing = try await provider.existingMessageIDs(folder: group.folder, among: Set(group.entries.map(\.messageID).filter { !$0.isEmpty }))
            }
            for e in group.entries {
                try Task.checkCancellation()
                done += 1
                if !e.messageID.isEmpty, existing.contains(e.messageID) {
                    report.skipped += 1
                } else {
                    do {
                        try await provider.append(raw: try repo.data(sha: e.sha256), to: group.folder, flags: e.flags.subtracting(.deleted), date: e.date)
                        report.restored += 1
                        if !e.messageID.isEmpty { existing.insert(e.messageID) }
                    } catch is CancellationError {
                        throw CancellationError()
                    } catch {
                        report.failed += 1
                        if report.errors.count < 10 { report.errors.append("\(e.subject): \(error.localizedDescription)") }
                    }
                }
                progress(done, entries.count)
            }
        }
        return report
    }
}
