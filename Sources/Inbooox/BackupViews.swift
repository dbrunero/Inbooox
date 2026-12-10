import SwiftUI
import AppKit
import UniformTypeIdentifiers
import InboooxCore

struct BackupModule: View {
    @Environment(AppModel.self) private var model
    @State private var selectedID: String? = BackupModule.allID
    @State private var sheet: Sheet?
    @State private var renaming = false
    @State private var newName = ""
    static let allID = "__tutto__"

    private enum Sheet: String, Identifiable { case newBackup, archiveOld, automatic; var id: String { rawValue } }

    private func chooseLocation() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.prompt = "Usa questa cartella"
        panel.message = "Scegli un archivio Inbooox esistente (anche da un altro Mac o disco esterno) oppure una cartella vuota per crearne uno nuovo."
        if panel.runModal() == .OK, let url = panel.url { model.setBackupRoot(url); selectedID = Self.allID }
    }

    private func importArchive() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.prompt = "Importa"
        panel.message = "Scegli un archivio Inbooox (da un altro disco, un altro Mac o dalla versione Windows): i suoi backup entrano nella timeline."
        if panel.runModal() == .OK, let url = panel.url { model.importArchive(from: url) }
    }

    /// I backup raggruppati per anno e mese, dal più recente.
    private var timeline: [(year: Int, months: [(month: Date, items: [SnapshotInfo])])] {
        let cal = Calendar.current
        var years: [(year: Int, months: [(month: Date, items: [SnapshotInfo])])] = []
        for info in model.snapshots.sorted(by: { $0.createdAt > $1.createdAt }) {
            let year = cal.component(.year, from: info.createdAt)
            let month = cal.date(from: cal.dateComponents([.year, .month], from: info.createdAt)) ?? info.createdAt
            if years.last?.year != year { years.append((year, [])) }
            if years[years.count - 1].months.last?.month != month { years[years.count - 1].months.append((month, [])) }
            let m = years[years.count - 1].months.count - 1
            years[years.count - 1].months[m].items.append(info)
        }
        return years
    }

    private func importFiles() {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        panel.canChooseDirectories = false
        panel.message = "Scegli file .eml o .mbox da portare nell'archivio."
        if panel.runModal() == .OK { model.importMail(from: panel.urls) }
    }

    private var subtitle: String {
        let n = model.archiveCount
        return "\(n == 1 ? "1 messaggio" : "\(n) messaggi") · \(formatBytes(model.archiveBytes))"
    }

    var body: some View {
        NavigationSplitView {
            VStack(spacing: 0) {
                PaneHeader(title: model.archiveName, subtitle: subtitle) {
                    Menu {
                        Button("Rinomina archivio…") { newName = model.archiveName; renaming = true }
                        Button("Verifica integrità") { model.verifyArchive() }.disabled(model.isVerifying)
                        Button("Backup automatici…") { sheet = .automatic }
                        Divider()
                        let others = model.archiveRoots.filter { $0 != model.backupRoot.path }
                        if !others.isEmpty {
                            Menu("Passa a un altro archivio") {
                                ForEach(others, id: \.self) { path in
                                    Button(path.replacingOccurrences(of: NSHomeDirectory(), with: "~")) { model.setBackupRoot(URL(fileURLWithPath: path)); selectedID = Self.allID }
                                }
                            }
                        }
                        Button("Collega o crea un archivio…") { chooseLocation() }.disabled(model.isBackingUp)
                        Button("Mostra nel Finder") { NSWorkspace.shared.open(model.backupRoot) }
                    } label: { Image(systemName: "ellipsis.circle") }
                        .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
                        .help("Gestione dell'archivio").accessibilityLabel("Gestione dell'archivio")
                }
                HStack(spacing: 4) {
                    Image(systemName: "externaldrive").foregroundStyle(.secondary)
                    Text(model.backupRoot.path.replacingOccurrences(of: NSHomeDirectory(), with: "~"))
                        .font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle).help(model.backupRoot.path)
                    Spacer(minLength: 0)
                }
                .padding(.horizontal, 16).padding(.bottom, 10)
                VStack(spacing: 8) {
                    Button { sheet = .newBackup } label: { Label("Nuovo backup", systemImage: "plus").frame(maxWidth: .infinity) }
                        .prominent().disabled(model.accounts.isEmpty || model.isBackingUp)
                    HStack(spacing: 8) {
                        Menu {
                            Button("Archivio Inbooox…") { importArchive() }
                            Button("File .eml o .mbox…") { importFiles() }
                        } label: { Label("Importa", systemImage: "square.and.arrow.down").frame(maxWidth: .infinity) }
                            .disabled(model.isBackingUp)
                            .help("Porta nella timeline i backup di un altro archivio Inbooox o posta esportata da altri programmi")
                        Button { sheet = .archiveOld } label: { Label("Archivia", systemImage: "archivebox").frame(maxWidth: .infinity) }
                            .disabled(model.accounts.isEmpty || model.isBackingUp)
                            .help("Salva in locale la posta più vecchia: sul server resta dov'è")
                    }
                }
                .padding(.horizontal, 16).padding(.bottom, 10)
                if let p = model.backupProgress { progressCard(p) }
                if model.isVerifying {
                    HStack(spacing: 8) { ProgressView().controlSize(.small); Text("Verifico l'archivio…").font(.callout) }
                        .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 16).padding(.bottom, 10)
                } else if let r = model.lastReport {
                    Label(r.isHealthy ? "Integro: \(r.objects) messaggi verificati" : "\(r.corrupted.count) danneggiati, \(r.missing) mancanti",
                          systemImage: r.isHealthy ? "checkmark.shield.fill" : "exclamationmark.shield.fill")
                        .font(.callout).foregroundStyle(r.isHealthy ? Color.green : Color.red)
                        .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 16).padding(.bottom, 10)
                }
                Divider()
                List(selection: $selectedID) {
                    Label {
                        VStack(alignment: .leading, spacing: 1) {
                            Text("Tutto l'archivio").font(.system(size: 13, weight: .semibold))
                            Text("Ogni messaggio salvato, con ricerca nel testo").font(.caption).foregroundStyle(.secondary)
                        }
                    } icon: { Image(systemName: "archivebox.fill").foregroundStyle(Theme.accent) }
                        .padding(.vertical, 4).tag(Self.allID)
                    if model.snapshots.isEmpty {
                        Section("Timeline") {
                            Text("Ancora vuota. Crea un backup o importane uno: ogni punto è una fotografia della posta in quel momento, da sfogliare e ripristinare anche dopo anni.")
                                .font(.caption).foregroundStyle(.secondary)
                        }
                    }
                    ForEach(timeline, id: \.year) { year in
                        Section(String(year.year)) {
                            ForEach(year.months, id: \.month) { month in
                                Text(Format.monthName(month.month)).font(.caption.weight(.semibold)).foregroundStyle(.secondary)
                                    .padding(.leading, 24).selectionDisabled()
                                ForEach(Array(month.items.enumerated()), id: \.element.id) { i, info in
                                    TimelineRow(info: info, isFirst: i == 0, isLast: i == month.items.count - 1).tag(info.id)
                                }
                            }
                        }
                    }
                }
                .listStyle(.sidebar)
            }
            .safeAreaInset(edge: .top, spacing: 0) { ModuleSwitcher() }
            .navigationSplitViewColumnWidth(min: 290, ideal: 320, max: 420)
        } detail: {
            Group {
                if selectedID == Self.allID {
                    SnapshotBrowser(info: nil).id(model.backupRoot.path + "\(model.snapshots.count)")
                } else if let id = selectedID, let info = model.snapshots.first(where: { $0.id == id }) {
                    SnapshotBrowser(info: info).id(id)
                } else {
                    VStack(spacing: 12) {
                        LogoMark(size: 14)
                        Text("Scegli cosa sfogliare").foregroundStyle(.secondary)
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(.background)
        }
        .sheet(item: $sheet) { which in
            switch which {
            case .newBackup: NewBackupSheet()
            case .archiveOld: ArchiveOldSheet()
            case .automatic: AutoBackupSheet()
            }
        }
        .alert("Rinomina archivio", isPresented: $renaming) {
            TextField("Nome", text: $newName)
            Button("Annulla", role: .cancel) {}
            Button("Salva") { model.renameArchive(newName) }
        }
        .onChange(of: model.snapshots.map(\.id)) { _, ids in
            if let s = selectedID, s != Self.allID, !ids.contains(s) { selectedID = Self.allID }
        }
    }

    private func progressCard(_ p: BackupProgress) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text("Operazione in corso").font(.callout.weight(.semibold))
                Spacer()
                Button("Annulla") { model.cancelBackup() }.controlSize(.small)
            }
            if p.total > 0 { ProgressView(value: Double(min(p.done, p.total)), total: Double(p.total)) } else { ProgressView().progressViewStyle(.linear) }
            Text(p.folder).font(.caption).lineLimit(1)
            Text("\(p.done) di \(p.total) · \(p.downloaded) nuovi scaricati" + (p.failed > 0 ? " · \(p.failed) errori" : ""))
                .font(.caption).foregroundStyle(.secondary)
        }
        .padding(12)
        .background(Theme.accent.opacity(0.10), in: RoundedRectangle(cornerRadius: 10))
        .padding(.horizontal, 12).padding(.bottom, 10)
    }
}

/// Un punto della timeline: un backup, un'archiviazione o un'importazione, con il giorno e quanto ha portato.
struct TimelineRow: View {
    let info: SnapshotInfo
    var isFirst = false
    var isLast = false

    private var kind: (icon: String, label: String, color: Color) {
        if let from = info.importedFrom { return ("square.and.arrow.down.on.square", "Da \(from)", .blue) }
        if info.isImport { return ("square.and.arrow.down", "Importazione", .blue) }
        if info.isArchival == true { return ("archivebox", "Archiviazione", .purple) }
        if info.isAutomatic == true { return ("clock.arrow.2.circlepath", "Automatico", .gray) }
        return ("camera.aperture", "Backup", Theme.accent)
    }

    private static func count(_ n: Int) -> String { n.formatted(.number.locale(Locale(identifier: "it_IT"))) }

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            ZStack(alignment: .top) {
                VStack(spacing: 0) {
                    Rectangle().fill(isFirst ? Color.clear : Color.secondary.opacity(0.3)).frame(width: 2, height: 10)
                    Rectangle().fill(isLast ? Color.clear : Color.secondary.opacity(0.3)).frame(width: 2).frame(maxHeight: .infinity)
                }
                Circle().fill(kind.color).frame(width: 11, height: 11)
                    .overlay(Circle().strokeBorder(Color(nsColor: .windowBackgroundColor), lineWidth: 2))
                    .padding(.top, 5)
            }
            .frame(width: 14)
            .frame(maxHeight: .infinity)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(Format.moment(info.createdAt)).font(.system(size: 13, weight: .semibold))
                    Label(kind.label, systemImage: kind.icon).labelStyle(.titleAndIcon)
                        .font(.system(size: 10, weight: .semibold)).foregroundStyle(kind.color).lineLimit(1)
                        .padding(.horizontal, 5).padding(.vertical, 1).background(kind.color.opacity(0.12), in: Capsule())
                }
                Text(info.note.isEmpty ? info.summary : info.note).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                Text("\(Self.count(info.messageCount)) messaggi · +\(Self.count(info.newObjects)) nuovi · \(formatBytes(info.totalBytes))")
                    .font(.caption).foregroundStyle(.secondary)
            }
            .padding(.vertical, 6)
        }
        .listRowInsets(EdgeInsets(top: 0, leading: 10, bottom: 0, trailing: 8))
        .accessibilityElement(children: .combine)
    }
}

// MARK: - Sfogliare uno snapshot o tutto l'archivio

struct SnapshotBrowser: View {
    @Environment(AppModel.self) private var model
    /// `nil` = tutto l'archivio, con ricerca nel testo completo.
    let info: SnapshotInfo?
    @State private var entries: [SnapshotEntry]?
    @State private var folderKey = ""
    @State private var search = ""
    @State private var selected: Set<String> = []
    @State private var missing: Set<String>?
    @State private var onlyMissing = false
    @State private var comparing = false
    @State private var preview: ParsedMessage?
    @State private var showRestore = false
    @State private var confirmDelete = false

    private var folders: [(key: String, name: String, count: Int)] {
        Dictionary(grouping: entries ?? [], by: \.folderKey)
            .map { ($0.key, "\($0.value[0].accountName) › \($0.value[0].folderName)", $0.value.count) }
            .sorted { $0.1 < $1.1 }
    }

    private var filtered: [SnapshotEntry] {
        let q = info == nil ? "" : search.trimmingCharacters(in: .whitespaces).lowercased()
        return (entries ?? []).filter { e in
            if !folderKey.isEmpty, e.folderKey != folderKey { return false }
            if onlyMissing, let missing, !missing.contains(e.id) { return false }
            if !q.isEmpty, !(e.subject.lowercased().contains(q) || e.fromName.lowercased().contains(q) || e.fromEmail.lowercased().contains(q)) { return false }
            return true
        }.sorted { $0.date > $1.date }
    }

    /// Ciò su cui agiscono Ripristina ed Esporta: la selezione, oppure tutto ciò che è visibile.
    private var target: [SnapshotEntry] {
        let visible = filtered
        return selected.isEmpty ? visible : visible.filter { selected.contains($0.id) }
    }

    private func compare() {
        guard let entries else { return }
        comparing = true
        Task {
            do {
                let result = try await model.missingOnServer(entries.filter { $0.accountID != "import" })
                missing = result
                onlyMissing = !result.isEmpty
                model.say(result.isEmpty ? "Tutti questi messaggi sono ancora sul server." : "\(result.count) messaggi non sono più sul server: li trovi qui, pronti da ripristinare.")
            } catch { model.report(error) }
            comparing = false
        }
    }

    private func export(mbox: Bool) {
        let chosen = target
        if mbox {
            let panel = NSSavePanel()
            panel.nameFieldStringValue = "Inbooox \(info?.id ?? "archivio").mbox"
            if panel.runModal() == .OK, let url = panel.url { model.exportEntries(chosen, asMbox: true, to: url) }
        } else {
            let panel = NSOpenPanel()
            panel.canChooseDirectories = true
            panel.canChooseFiles = false
            panel.canCreateDirectories = true
            panel.prompt = "Esporta qui"
            if panel.runModal() == .OK, let url = panel.url { model.exportEntries(chosen, asMbox: false, to: url) }
        }
    }

    private var title: String { info.map { Format.stamp($0.createdAt) } ?? "Tutto l'archivio" }

    private var subtitle: String {
        guard let info else { return "Tutti i messaggi salvati, sempre consultabili anche senza connessione" }
        return [info.note, info.summary, info.accounts.joined(separator: ", ")].filter { !$0.isEmpty }.joined(separator: " · ")
    }

    var body: some View {
        let rows = filtered
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                TextField(info == nil ? "Cerca in tutto il testo dei messaggi" : "Cerca per oggetto o mittente", text: $search)
                    .textFieldStyle(.roundedBorder).frame(maxWidth: 300)
                Picker("Cartella", selection: $folderKey) {
                    Text("Tutte le cartelle (\(entries?.count ?? 0))").tag("")
                    ForEach(folders, id: \.key) { f in Text("\(f.name) (\(f.count))").tag(f.key) }
                }
                .labelsHidden().frame(maxWidth: 260)
                if missing != nil {
                    Toggle("Solo mancanti sul server", isOn: $onlyMissing).toggleStyle(.checkbox)
                }
                Spacer()
                Text(selected.isEmpty ? "\(rows.count) messaggi" : "\(target.count) selezionati di \(rows.count)")
                    .font(.caption).foregroundStyle(.secondary)
            }
            .padding(.horizontal, 16).padding(.vertical, 10)
            if let info, !info.warnings.isEmpty {
                Label(info.warnings.prefix(2).joined(separator: " — "), systemImage: "exclamationmark.triangle")
                    .font(.caption).foregroundStyle(.orange).lineLimit(2)
                    .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 16).padding(.bottom, 8)
            }
            Divider()
            if entries == nil {
                ProgressView("Carico…").frame(maxHeight: .infinity)
            } else if rows.isEmpty {
                ContentUnavailableView(search.isEmpty ? "Archivio vuoto" : "Nessun risultato", systemImage: search.isEmpty ? "archivebox" : "magnifyingglass",
                                       description: Text(search.isEmpty ? "Crea un backup per iniziare a conservare la tua posta." : "Prova con altre parole."))
                    .frame(maxHeight: .infinity)
            } else {
                HSplitView {
                    List(selection: $selected) {
                        ForEach(rows) { e in EntryRow(entry: e, isMissing: missing?.contains(e.id) ?? false).tag(e.id) }
                    }
                    .listStyle(.inset)
                    .frame(minWidth: 320, idealWidth: 400)
                    Group {
                        if let preview {
                            MessageContent(parsed: preview)
                        } else {
                            Text(selected.count > 1 ? "\(selected.count) messaggi selezionati" : "Seleziona un messaggio per l'anteprima")
                                .foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
                        }
                    }
                    .frame(minWidth: 340, maxWidth: .infinity, maxHeight: .infinity)
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        .navigationTitle(title)
        .navigationSubtitle(subtitle)
        .toolbar {
            ToolbarItemGroup {
                Button { compare() } label: {
                    if comparing { ProgressView().controlSize(.small) } else { Label("Confronta con il server", systemImage: "arrow.left.arrow.right") }
                }
                .disabled(comparing || entries == nil || model.accounts.isEmpty).help("Trova i messaggi che oggi sul server non ci sono più")
                Menu {
                    Button("Come file .eml in una cartella…") { export(mbox: false) }
                    Button("Come unico file .mbox…") { export(mbox: true) }
                } label: { Label("Esporta", systemImage: "square.and.arrow.up") }
                    .fixedSize().disabled(rows.isEmpty)
                Button { showRestore = true } label: { Label("Ripristina…", systemImage: "arrow.uturn.backward").labelStyle(.titleAndIcon) }
                    .help("Ripristina sul server i messaggi selezionati (o tutti quelli visibili)").disabled(rows.isEmpty || model.accounts.isEmpty)
                if info != nil {
                    Button(role: .destructive) { confirmDelete = true } label: { Image(systemName: "trash") }
                        .help("Elimina questo snapshot").accessibilityLabel("Elimina questo snapshot")
                }
            }
        }
        .task(id: info == nil ? search : "") {
            if let info {
                if entries == nil { entries = await model.loadSnapshot(info.id)?.entries ?? [] }
            } else {
                if entries != nil { try? await Task.sleep(nanoseconds: 250_000_000) }
                if Task.isCancelled { return }
                entries = await model.archiveEntries(search: search)
            }
        }
        .onChange(of: selected) { _, ids in
            if ids.count == 1, let entry = entries?.first(where: { $0.id == ids.first }) {
                preview = model.snapshotMessage(entry)
            } else {
                preview = nil
            }
        }
        .sheet(isPresented: $showRestore) { RestoreSheet(entries: target, snapshotDate: info?.createdAt) }
        .confirmationDialog("Eliminare questo snapshot?", isPresented: $confirmDelete) {
            Button("Elimina snapshot", role: .destructive) { if let info { model.deleteSnapshot(info) } }
        } message: {
            Text("I messaggi salvati solo in questo snapshot verranno rimossi dall'archivio. La posta sul server non viene toccata.")
        }
    }
}

struct EntryRow: View {
    let entry: SnapshotEntry
    let isMissing: Bool
    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 5) {
                Text(entry.fromName.isEmpty ? entry.fromEmail : entry.fromName).font(.system(size: 13, weight: .medium)).lineLimit(1)
                Spacer(minLength: 4)
                if isMissing {
                    Text("non più sul server").font(.system(size: 10, weight: .semibold)).foregroundStyle(Theme.accent)
                        .padding(.horizontal, 5).padding(.vertical, 1).background(Theme.accent.opacity(0.12), in: Capsule())
                }
                if entry.hasAttachments { Image(systemName: "paperclip").font(.system(size: 10)).foregroundStyle(.secondary) }
                if entry.flags.contains(.flagged) { Image(systemName: "flag.fill").font(.system(size: 10)).foregroundStyle(Theme.accent) }
                Text(Format.list(entry.date)).font(.caption).foregroundStyle(.secondary)
            }
            Text(entry.subject.isEmpty ? "(senza oggetto)" : entry.subject).font(.system(size: 12.5)).lineLimit(1)
            Text("\(entry.folderName) · \(formatBytes(entry.size))").font(.caption2).foregroundStyle(.tertiary)
        }
        .padding(.vertical, 3)
    }
}

// MARK: - Restore

struct RestoreSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let entries: [SnapshotEntry]
    let snapshotDate: Date?
    @State private var accountID = ""
    @State private var folderID = ""
    @State private var skipExisting = true

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Ripristina dal backup").font(.title2.weight(.semibold))
            Text("\(entries.count) messaggi \(snapshotDate.map { "dallo snapshot del " + Format.stamp($0) } ?? "dall'archivio") verranno ricaricati sul server, con data e contrassegni originali.")
                .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Form {
                Picker("Account di destinazione", selection: $accountID) {
                    ForEach(model.accounts) { Text("\($0.name) · \($0.email)").tag($0.id) }
                }
                Picker("Cartella", selection: $folderID) {
                    Text("Le cartelle originali").tag("")
                    Divider()
                    ForEach(model.folders(of: accountID)) { Text($0.name).tag($0.id) }
                }
                Toggle("Salta i messaggi già presenti sul server", isOn: $skipExisting)
            }
            .formStyle(.grouped).scrollDisabled(true).frame(height: 170)
            Text(folderID.isEmpty ? "Ogni messaggio torna nella cartella in cui si trovava. Le cartelle che non esistono più vengono ricreate."
                                  : "Tutti i messaggi finiscono nella cartella scelta.")
                .font(.caption).foregroundStyle(.secondary)
            if let p = model.restoreProgress {
                ProgressView(value: Double(p.done), total: Double(max(p.total, 1))) { Text("Ripristino \(p.done) di \(p.total)…").font(.caption) }
            }
            HStack {
                Spacer()
                Button("Annulla") { dismiss() }.keyboardShortcut(.cancelAction).disabled(model.restoreProgress != nil)
                Button("Ripristina") {
                    guard let account = model.account(accountID) else { return }
                    Task {
                        await model.restore(entries, to: account, folder: folderID.isEmpty ? nil : model.folder(folderID), skipExisting: skipExisting)
                        dismiss()
                    }
                }
                .prominent().keyboardShortcut(.defaultAction)
                .disabled(model.restoreProgress != nil || model.account(accountID) == nil)
            }
        }
        .padding(22).frame(width: 520)
        .onAppear {
            let original = entries.first.flatMap { e in model.account(e.accountID) ?? model.accounts.first { $0.email.lowercased() == e.accountEmail.lowercased() } }
            accountID = (original ?? model.accounts.first)?.id ?? ""
        }
        .onChange(of: accountID) { _, _ in folderID = "" }
    }
}

// MARK: - Nuovo backup

struct NewBackupSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var chosen: Set<String> = []
    @State private var useSince = false
    @State private var since = Calendar.current.date(byAdding: .year, value: -1, to: Date()) ?? Date()
    @State private var useBefore = false
    @State private var before = Date()
    @State private var onlyFlagged = false
    @State private var onlyUnread = false
    @State private var limitSize = false
    @State private var maxSizeMB = 25
    @State private var note = ""

    private func defaults(for account: Account) -> [MailFolder] {
        model.folders(of: account.id).filter { f in
            if f.role == .spam || f.role == .trash { return false }
            if account.kind == .gmail, f.role == .starred || f.role == .archive { return false }
            return true
        }
    }

    private func preset(_ title: String, since s: Int?, before b: Int?) -> some View {
        Button(title) {
            let cal = Calendar.current
            useSince = s != nil
            useBefore = b != nil
            if let s { since = cal.date(byAdding: .year, value: -s, to: Date()) ?? Date() }
            if let b { before = cal.date(byAdding: .year, value: -b, to: Date()) ?? Date() }
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Nuovo backup").font(.title2.weight(.semibold))
            HStack(alignment: .top, spacing: 18) {
                VStack(alignment: .leading, spacing: 6) {
                    Text("Cosa salvare").font(.headline)
                    List {
                        ForEach(model.accounts) { account in
                            let all = model.folders(of: account.id)
                            Section {
                                ForEach(all) { f in
                                    Toggle(isOn: Binding(get: { chosen.contains(f.id) },
                                                         set: { if $0 { chosen.insert(f.id) } else { chosen.remove(f.id) } })) {
                                        HStack {
                                            Label(f.name, systemImage: f.role.icon)
                                            Spacer()
                                            if f.total > 0 { Text("\(f.total)").font(.caption).foregroundStyle(.secondary) }
                                        }
                                    }
                                    .toggleStyle(.checkbox)
                                }
                            } header: {
                                HStack {
                                    Circle().fill(Theme.color(account.colorIndex)).frame(width: 7, height: 7)
                                    Text(account.name)
                                    Spacer()
                                    Button("Tutte") { chosen.formUnion(all.map(\.id)) }.buttonStyle(.link).font(.caption)
                                    Button("Nessuna") { chosen.subtract(all.map(\.id)) }.buttonStyle(.link).font(.caption)
                                }
                            }
                        }
                    }
                    .listStyle(.bordered).frame(width: 300, height: 330)
                }
                VStack(alignment: .leading, spacing: 10) {
                    HStack {
                        Text("Periodo").font(.headline)
                        Spacer()
                        Menu("Scorciatoie") {
                            preset("Tutta la posta", since: nil, before: nil)
                            preset("Solo l'ultimo anno", since: 1, before: nil)
                            preset("Più vecchia di 1 anno", since: nil, before: 1)
                            preset("Più vecchia di 3 anni", since: nil, before: 3)
                        }
                        .fixedSize()
                    }
                    HStack {
                        Toggle("Dal", isOn: $useSince).toggleStyle(.checkbox).frame(width: 70, alignment: .leading)
                        DatePicker("", selection: $since, displayedComponents: .date).labelsHidden().disabled(!useSince)
                    }
                    HStack {
                        Toggle("Fino al", isOn: $useBefore).toggleStyle(.checkbox).frame(width: 70, alignment: .leading)
                        DatePicker("", selection: $before, displayedComponents: .date).labelsHidden().disabled(!useBefore)
                    }
                    Divider()
                    Text("Filtri").font(.headline)
                    Toggle("Solo i messaggi contrassegnati", isOn: $onlyFlagged).toggleStyle(.checkbox)
                    Toggle("Solo i messaggi non letti", isOn: $onlyUnread).toggleStyle(.checkbox)
                    HStack {
                        Toggle("Salta i messaggi più grandi di", isOn: $limitSize).toggleStyle(.checkbox)
                        TextField("", value: $maxSizeMB, format: .number).frame(width: 46).disabled(!limitSize)
                        Text("MB")
                    }
                    Divider()
                    Text("Nota").font(.headline)
                    TextField("Es. \"Prima di svuotare la casella\"", text: $note).textFieldStyle(.roundedBorder)
                    Spacer(minLength: 0)
                    Text("Vengono scaricati solo i messaggi non ancora presenti nell'archivio. La posta sul server non viene modificata.")
                        .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                .frame(width: 300, height: 356)
            }
            HStack {
                Text(chosen.count == 1 ? "1 cartella scelta" : "\(chosen.count) cartelle scelte").font(.callout).foregroundStyle(.secondary)
                Spacer()
                Button("Annulla") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Avvia backup") {
                    model.startBackup(BackupOptions(folderIDs: Array(chosen), since: useSince ? since : nil, before: useBefore ? before : nil,
                                                    onlyFlagged: onlyFlagged, onlyUnread: onlyUnread,
                                                    maxSizeMB: limitSize ? max(1, maxSizeMB) : nil, note: note))
                    dismiss()
                }
                .prominent().keyboardShortcut(.defaultAction).disabled(chosen.isEmpty)
            }
        }
        .padding(22)
        .onAppear { chosen = Set(model.accounts.flatMap { defaults(for: $0) }.map(\.id)) }
    }
}

// MARK: - Archiviazione della posta vecchia

struct ArchiveOldSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var chosen: Set<String> = []
    @State private var years = 2

    private var cutoff: Date { Calendar.current.date(byAdding: .year, value: -years, to: Date()) ?? Date() }
    private var countText: String { chosen.count == 1 ? "1 cartella" : "\(chosen.count) cartelle" }
    private var ageText: String { years == 1 ? "1 anno" : "\(years) anni" }
    private func start() {
        model.archiveOldMail(folderIDs: chosen, before: cutoff, note: "Posta più vecchia di " + ageText)
        dismiss()
    }
    private func toggle(_ f: MailFolder) -> Binding<Bool> {
        Binding(get: { chosen.contains(f.id) }, set: { if $0 { chosen.insert(f.id) } else { chosen.remove(f.id) } })
    }
    private func eligible(_ a: Account) -> [MailFolder] {
        model.folders(of: a.id).filter { f in
            let excluded: [FolderRole] = [.trash, .spam, .drafts, .starred]
            if excluded.contains(f.role) { return false }
            return !(a.kind == .gmail && f.role == .archive)
        }
    }

    private var agePicker: some View {
        Picker("Archivia i messaggi più vecchi di", selection: $years) {
            ForEach([1, 2, 3, 5, 10], id: \.self) { n in
                Text(n == 1 ? "1 anno" : "\(n) anni").tag(n)
            }
        }
        .fixedSize()
    }

    private var folderList: some View {
        List {
            ForEach(model.accounts) { account in
                Section(account.name) {
                    ForEach(eligible(account)) { f in
                        Toggle(isOn: toggle(f)) { Label(f.name, systemImage: f.role.icon) }.toggleStyle(.checkbox)
                    }
                }
            }
        }
        .listStyle(.bordered).frame(height: 220)
    }

    private var footer: some View {
        HStack {
            Text(countText).font(.callout).foregroundStyle(.secondary)
            Spacer()
            Button("Annulla") { dismiss() }.keyboardShortcut(.cancelAction)
            Button("Archivia") { start() }.prominent().disabled(chosen.isEmpty)
        }
    }

    private func preselect() {
        var ids = Set<String>()
        for account in model.accounts {
            for f in eligible(account) where f.role == .inbox || f.role == .sent { ids.insert(f.id) }
        }
        chosen = ids
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Archivia posta vecchia").font(.title2.weight(.semibold))
            Text("I messaggi più vecchi vengono salvati nell'archivio locale e verificati uno per uno. Sul server restano dove sono: avrai sempre una doppia copia, consultabile e ripristinabile anche da qui.")
                .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            agePicker
            folderList
            Label("Nessun messaggio viene eliminato o spostato sul server.", systemImage: "checkmark.shield")
                .font(.callout).foregroundStyle(.secondary)
            footer
        }
        .padding(22).frame(width: 540)
        .onAppear { preselect() }
    }
}

// MARK: - Backup automatici

struct AutoBackupSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        @Bindable var model = model
        VStack(alignment: .leading, spacing: 14) {
            Text("Backup automatici").font(.title2.weight(.semibold))
            Form {
                Picker("Frequenza", selection: $model.autoBackupInterval) {
                    Text("Mai").tag("off")
                    Text("Ogni giorno").tag("daily")
                    Text("Ogni settimana").tag("weekly")
                }
                Stepper("Conserva gli ultimi \(model.autoBackupKeep) snapshot automatici", value: $model.autoBackupKeep, in: 1...60)
                    .disabled(model.autoBackupInterval == "off")
            }
            .formStyle(.grouped).scrollDisabled(true).frame(height: 120)
            Text("Vengono salvate tutte le cartelle tranne spam e cestino. I backup partono mentre Inbooox è aperto; gli snapshot manuali e le archiviazioni non vengono mai eliminati in automatico.")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            HStack { Spacer(); Button("Fine") { dismiss() }.prominent().keyboardShortcut(.defaultAction) }
        }
        .padding(22).frame(width: 460)
    }
}
