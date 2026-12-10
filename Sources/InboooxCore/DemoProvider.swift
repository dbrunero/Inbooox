import Foundation

/// Account dimostrativo, tutto in locale: serve per provare l'app (e nei test) senza credenziali.
public final class DemoProvider: MailProvider, @unchecked Sendable {
    public let account: Account
    private let fileURL: URL?
    private let lock = NSLock()

    private struct Stored: Codable { var uid: Int; var raw: Data; var flags: Int }
    private struct State: Codable { var nextUID = 1; var boxes: [String: [Stored]] = [:] }
    private var state = State()

    static let standard: [(path: String, name: String, role: FolderRole)] = [
        ("INBOX", "Posta in arrivo", .inbox), ("Sent", "Inviata", .sent), ("Drafts", "Bozze", .drafts),
        ("Archive", "Archivio", .archive), ("Spam", "Spam", .spam), ("Trash", "Cestino", .trash),
    ]

    /// - Parameter fileURL: dove salvare lo stato; `nil` lo tiene solo in memoria.
    public init(account: Account, fileURL: URL?, seed: Bool = true) {
        self.account = account
        self.fileURL = fileURL
        if let fileURL, let data = try? Data(contentsOf: fileURL), let saved = try? JSONDecoder().decode(State.self, from: data) {
            state = saved
        } else {
            for s in Self.standard { state.boxes[s.path] = [] }
            if seed { seedMessages() }
            persist()
        }
    }

    private func persist() {
        guard let fileURL, let data = try? JSONEncoder().encode(state) else { return }
        try? data.write(to: fileURL, options: .atomic)
    }

    private func add(_ raw: Data, to path: String, flags: MessageFlags) {
        state.boxes[path, default: []].append(Stored(uid: state.nextUID, raw: raw, flags: flags.rawValue))
        state.nextUID += 1
    }

    private func seedMessages() {
        let me = account.sender
        func make(_ name: String, _ email: String, _ subject: String, _ body: String, daysAgo: Double,
                  bulk: Bool = false, attachment: OutgoingAttachment? = nil, outgoing: Bool = false) -> Data {
            let other = MailAddress(name: name, email: email)
            var m = OutgoingMessage(from: outgoing ? me : other, to: [outgoing ? other : me], subject: subject, textBody: body)
            m.date = Date().addingTimeInterval(-daysAgo * 86400)
            if let attachment { m.attachments = [attachment] }
            var raw = m.build()
            if bulk, let text = String(data: raw, encoding: .utf8) {
                raw = Data(text.replacingOccurrences(of: "MIME-Version: 1.0", with: "List-Unsubscribe: <mailto:stop@\(email.components(separatedBy: "@").last ?? "example.com")>\r\nMIME-Version: 1.0").utf8)
            }
            return raw
        }
        let ics = ICS.export([CalendarEvent(title: "Sopralluogo cantiere", start: Date().addingTimeInterval(3 * 86400), end: Date().addingTimeInterval(3 * 86400 + 5400), location: "Via Roma 12, Torino")])
        add(make("Giulia Ferrero", "giulia.ferrero@example.com", "Preventivo ristrutturazione: versione aggiornata",
                 "Ciao,\n\nti allego il preventivo rivisto dopo il sopralluogo di martedì. Ho separato le voci dell'impianto elettrico come avevi chiesto.\n\nFammi sapere se possiamo procedere entro venerdì, così blocco la squadra.\n\nGiulia",
                 daysAgo: 0.1, attachment: OutgoingAttachment(filename: "preventivo-rev2.txt", mimeType: "text/plain", data: Data("Preventivo rev. 2\nDemolizioni: 1.800 €\nImpianto elettrico: 4.200 €\nTotale: 6.000 €\n".utf8))), to: "INBOX", flags: [])
        add(make("Marco Bianchi", "marco.bianchi@example.com", "Sopralluogo cantiere giovedì",
                 "Buongiorno,\n\nconfermo il sopralluogo. In allegato l'invito da aggiungere al calendario.\n\nMarco",
                 daysAgo: 0.6, attachment: OutgoingAttachment(filename: "sopralluogo.ics", mimeType: "text/calendar", data: Data(ics.utf8))), to: "INBOX", flags: [])
        add(make("Banca Esempio", "notifiche@banca.example.com", "Estratto conto di ottobre disponibile",
                 "Gentile cliente,\n\nil tuo estratto conto di ottobre è disponibile nell'area riservata.", daysAgo: 1.2, bulk: true), to: "INBOX", flags: [])
        add(make("Sara Colombo", "sara.colombo@example.com", "Re: Cena sabato?",
                 "Perfetto per le 20:30. Porto io il dolce!\n\nSara", daysAgo: 1.5), to: "INBOX", flags: [.seen, .flagged])
        add(make("Treni Esempio", "biglietti@treni.example.com", "Il tuo biglietto Torino–Milano",
                 "Grazie per il tuo acquisto.\nPartenza: Torino Porta Nuova 08:10\nArrivo: Milano Centrale 09:05\nCarrozza 6, posto 14A", daysAgo: 2.4, bulk: true), to: "INBOX", flags: [.seen])
        add(make("Luca Moretti", "luca.moretti@example.com", "Foto del matrimonio: selezione finale",
                 "Ciao,\n\nho caricato la selezione finale. Sono 240 scatti, dimmi se vuoi togliere o aggiungere qualcosa prima della stampa dell'album.\n\nLuca", daysAgo: 3.2), to: "INBOX", flags: [.seen])
        add(make("Newsletter Design", "news@design.example.com", "10 palette che funzionano davvero",
                 "Questa settimana: palette, tipografia e tre strumenti gratuiti da provare.", daysAgo: 4.0, bulk: true), to: "INBOX", flags: [])
        add(make("Elena Russo", "elena.russo@example.com", "Contratto firmato",
                 "Buonasera,\n\nle confermo la ricezione del contratto firmato. Procediamo con l'attivazione dal primo del mese.\n\nCordiali saluti,\nElena Russo", daysAgo: 6.5), to: "INBOX", flags: [.seen, .answered])
        add(make("Assicurazioni Esempio", "polizze@assicura.example.com", "Rinnovo polizza auto 2022",
                 "La tua polizza scade tra 30 giorni. Ecco le condizioni di rinnovo.", daysAgo: 1460), to: "INBOX", flags: [.seen])
        add(make("Paolo Greco", "paolo.greco@example.com", "Vecchio progetto: file sorgenti",
                 "Ti rimando i sorgenti del progetto del 2020, nel caso servissero ancora.\n\nPaolo", daysAgo: 2100), to: "INBOX", flags: [.seen, .flagged])
        add(make("Giulia Ferrero", "giulia.ferrero@example.com", "Re: Preventivo ristrutturazione",
                 "Grazie Giulia, lo guardo stasera e ti rispondo domani mattina.", daysAgo: 0.05, outgoing: true), to: "Sent", flags: [.seen])
        add(make("Sara Colombo", "sara.colombo@example.com", "Cena sabato?",
                 "Ciao Sara, ci siete sabato sera? Pensavo verso le 20:30 da noi.", daysAgo: 1.7, outgoing: true), to: "Sent", flags: [.seen])
        add(make("Ufficio Tecnico", "tecnico@comune.example.com", "Richiesta documenti",
                 "Buongiorno, vorrei sapere quali documenti servono per ", daysAgo: 0.3, outgoing: true), to: "Drafts", flags: [.seen, .draft])
        add(make("Studio Fiscale", "studio@fiscale.example.com", "Dichiarazione 2021: ricevuta",
                 "In allegato la ricevuta di presentazione. La conservi per cinque anni.", daysAgo: 1700), to: "Archive", flags: [.seen])
        add(make("Vincite Subito", "premi@lotteria.example.com", "Hai vinto un premio!!!",
                 "Clicca qui per riscattare il tuo premio.", daysAgo: 0.9, bulk: true), to: "Spam", flags: [])
    }

    // MARK: MailProvider

    private func folder(_ path: String) -> MailFolder {
        let known = Self.standard.first { $0.path == path }
        let list = state.boxes[path] ?? []
        return MailFolder(accountID: account.id, path: path, name: known?.name ?? path, role: known?.role ?? .other,
                          unread: list.filter { !MessageFlags(rawValue: $0.flags).contains(.seen) }.count, total: list.count)
    }

    public func listFolders() async throws -> [MailFolder] {
        lock.lock(); defer { lock.unlock() }
        return state.boxes.keys.map(folder).sorted { ($0.role.sortOrder, $0.name.lowercased()) < ($1.role.sortOrder, $1.name.lowercased()) }
    }

    private func key(_ folder: MailFolder, _ uid: Int) -> String { "demo|\(account.email)|\(folder.path)|\(uid)" }

    private func summary(_ folder: MailFolder, _ s: Stored) -> MessageSummary {
        let p = ParsedMessage(raw: s.raw)
        return MessageSummary(accountID: account.id, folderID: folder.id, remoteID: String(s.uid), remoteKey: key(folder, s.uid),
                              messageID: p.messageID, subject: p.subject, from: p.from, to: p.to, cc: p.cc, date: p.date ?? Date(),
                              flags: MessageFlags(rawValue: s.flags), snippet: p.snippet, hasAttachments: p.hasRealAttachments,
                              size: s.raw.count, isBulk: p.isBulk)
    }

    public func fetchSummaries(folder: MailFolder, query: FetchQuery) async throws -> [MessageSummary] {
        lock.lock(); defer { lock.unlock() }
        var list = (state.boxes[folder.path] ?? []).map { summary(folder, $0) }.filter { m in
            if let s = query.since, m.date < s { return false }
            if let b = query.before, m.date >= b { return false }
            if query.flaggedOnly, !m.flags.contains(.flagged) { return false }
            if query.unreadOnly, m.flags.contains(.seen) { return false }
            return true
        }.sorted { $0.date > $1.date }
        if let limit = query.limit { list = Array(list.prefix(limit)) }
        return list
    }

    public func listRefs(folder: MailFolder, query: FetchQuery) async throws -> [MessageRef] {
        try await fetchSummaries(folder: folder, query: query).map { MessageRef(remoteID: $0.remoteID, remoteKey: $0.remoteKey) }
    }

    public func fetchStates(folder: MailFolder, remoteIDs: [String]) async throws -> [String: MessageState] {
        lock.lock(); defer { lock.unlock() }
        let wanted = Set(remoteIDs)
        var out: [String: MessageState] = [:]
        for s in state.boxes[folder.path] ?? [] where wanted.contains(String(s.uid)) {
            out[String(s.uid)] = MessageState(flags: MessageFlags(rawValue: s.flags), size: s.raw.count)
        }
        return out
    }

    public func fetchRaw(folder: MailFolder, remoteID: String) async throws -> Data {
        lock.lock(); defer { lock.unlock() }
        guard let s = state.boxes[folder.path]?.first(where: { String($0.uid) == remoteID }) else { throw MailError("Messaggio non trovato.") }
        return s.raw
    }

    public func setFlags(folder: MailFolder, remoteIDs: [String], add: MessageFlags, remove: MessageFlags) async throws {
        lock.lock(); defer { lock.unlock() }
        let wanted = Set(remoteIDs)
        for i in (state.boxes[folder.path] ?? []).indices where wanted.contains(String(state.boxes[folder.path]![i].uid)) {
            let f = MessageFlags(rawValue: state.boxes[folder.path]![i].flags).union(add).subtracting(remove)
            state.boxes[folder.path]![i].flags = f.rawValue
        }
        persist()
    }

    public func move(folder: MailFolder, remoteIDs: [String], to: MailFolder) async throws {
        lock.lock(); defer { lock.unlock() }
        let wanted = Set(remoteIDs)
        let moving = (state.boxes[folder.path] ?? []).filter { wanted.contains(String($0.uid)) }
        state.boxes[folder.path]?.removeAll { wanted.contains(String($0.uid)) }
        for m in moving { add(m.raw, to: to.path, flags: MessageFlags(rawValue: m.flags)) }
        persist()
    }

    public func trash(folder: MailFolder, remoteIDs: [String]) async throws {
        if folder.role == .trash {
            lock.lock(); defer { lock.unlock() }
            let wanted = Set(remoteIDs)
            state.boxes[folder.path]?.removeAll { wanted.contains(String($0.uid)) }
            persist()
        } else {
            try await move(folder: folder, remoteIDs: remoteIDs, to: MailFolder(accountID: account.id, path: "Trash", name: "Cestino", role: .trash))
        }
    }

    public func archive(folder: MailFolder, remoteIDs: [String]) async throws {
        try await move(folder: folder, remoteIDs: remoteIDs, to: MailFolder(accountID: account.id, path: "Archive", name: "Archivio", role: .archive))
    }

    public func append(raw: Data, to: MailFolder, flags: MessageFlags, date: Date?) async throws {
        lock.lock(); defer { lock.unlock() }
        add(raw, to: to.path, flags: flags)
        persist()
    }

    public func createFolder(named: String) async throws -> MailFolder {
        lock.lock(); defer { lock.unlock() }
        if state.boxes[named] == nil { state.boxes[named] = [] }
        persist()
        return folder(named)
    }

    public func existingMessageIDs(folder: MailFolder, among: Set<String>) async throws -> Set<String> {
        lock.lock(); defer { lock.unlock() }
        let present = Set((state.boxes[folder.path] ?? []).map { ParsedMessage(raw: $0.raw).messageID })
        return among.intersection(present)
    }

    public func send(raw: Data, from: String, recipients: [String], deliveryReceipt: Bool) async throws -> Bool {
        lock.lock(); defer { lock.unlock() }
        add(raw, to: "Sent", flags: .seen)
        if recipients.contains(where: { $0.lowercased() == account.email.lowercased() }) { add(raw, to: "INBOX", flags: []) }
        persist()
        return true
    }
}
