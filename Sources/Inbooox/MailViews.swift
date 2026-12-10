import SwiftUI
import AppKit
import InboooxCore

// MARK: - Struttura della finestra

struct RootView: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        HStack(spacing: 0) {
            Group {
                switch model.module {
                case .mail: MailModule()
                case .calendar: CalendarModule()
                case .contacts: ContactsModule()
                case .backup: BackupModule()
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .overlay(alignment: .bottom) {
            if let banner = model.banner { BannerView(banner: banner) }
        }
        .animation(.easeOut(duration: 0.2), value: model.banner?.id)
        .sheet(isPresented: $model.showAccountEditor) { AccountEditor(existing: nil) }
        .frame(minWidth: 1040, minHeight: 620)
    }
}

// MARK: - Posta

struct MailModule: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        @Bindable var model = model
        if model.accounts.isEmpty {
            WelcomeView()
        } else {
            NavigationSplitView {
                MailSidebar().navigationSplitViewColumnWidth(min: 190, ideal: 225, max: 320)
            } content: {
                Group {
                    if model.selection == .unified(.tracked) { TrackedList() } else { MessageList() }
                }
                .navigationSplitViewColumnWidth(min: 310, ideal: 390, max: 560)
            } detail: {
                if model.selection == .unified(.tracked) { TrackedDetail() } else { ReaderPane() }
            }
            .searchable(text: $model.searchText, placement: .toolbar, prompt: "Cerca nella posta")
            .navigationTitle(model.searchText.isEmpty ? model.listTitle : "Risultati")
            .navigationSubtitle(model.messages.count == 1 ? "1 messaggio" : "\(model.messages.count) messaggi")
            .toolbar { toolbar }
            .confirmationDialog(permanentTitle, isPresented: Binding(get: { model.pendingPermanentDelete != nil }, set: { if !$0 { model.pendingPermanentDelete = nil } })) {
                Button("Elimina definitivamente", role: .destructive) {
                    if let ids = model.pendingPermanentDelete { model.deleteForever(ids) }
                    model.pendingPermanentDelete = nil
                }
                Button("Annulla", role: .cancel) { model.pendingPermanentDelete = nil }
            } message: {
                Text("L'operazione non si può annullare: i messaggi vengono rimossi anche dal server. Se li hai salvati in un backup restano nell'archivio.")
            }
            .confirmationDialog("Svuotare il cestino?", isPresented: $model.confirmEmptyTrash) {
                Button("Svuota cestino", role: .destructive) { model.emptyTrash() }
                Button("Annulla", role: .cancel) {}
            } message: {
                Text("Tutti i messaggi nel cestino vengono eliminati definitivamente, anche dal server. L'operazione non si può annullare.")
            }
        }
    }

    private var permanentTitle: String {
        let n = model.pendingPermanentDelete?.count ?? 0
        return n == 1 ? "Eliminare definitivamente questo messaggio?" : "Eliminare definitivamente \(n) messaggi?"
    }

    private func compose(_ id: UUID?) { if let id { openWindow(id: "compose", value: id) } }

    @ToolbarContentBuilder
    private var toolbar: some ToolbarContent {
        let ids = model.selectedIDs
        let none = ids.isEmpty
        let inSpace: Bool = { if case .space = model.selection { return true } else { return false } }()
        ToolbarItem(placement: .navigation) {
            Button { compose(model.newDraft()) } label: { Label("Nuovo messaggio", systemImage: "square.and.pencil") }
                .help("Nuovo messaggio (⌘N)")
        }
        ToolbarItemGroup {
            Button { compose(model.replyDraft(.reply)) } label: { Label("Rispondi", systemImage: "arrowshape.turn.up.left") }
                .help("Rispondi").disabled(model.opened == nil)
            Button { compose(model.replyDraft(.replyAll)) } label: { Label("Rispondi a tutti", systemImage: "arrowshape.turn.up.left.2") }
                .help("Rispondi a tutti").disabled(model.opened == nil)
            Button { compose(model.replyDraft(.forward)) } label: { Label("Inoltra", systemImage: "arrowshape.turn.up.right") }
                .help("Inoltra").disabled(model.opened == nil)
        }
        ToolbarItemGroup {
            Button { model.archive(ids) } label: { Label("Archivia", systemImage: "archivebox") }.help("Archivia").disabled(none || inSpace)
            if model.isTrashSelected {
                Button { model.restoreFromTrash(ids) } label: { Label("Rimetti in arrivo", systemImage: "arrow.uturn.backward") }
                    .help("Rimetti in Posta in arrivo").disabled(none)
            }
            Button { model.trash(ids) } label: { Label("Elimina", systemImage: "trash") }
                .help(inSpace ? "Rimuovi dallo spazio (la posta sul server non viene toccata)"
                      : (model.isTrashSelected ? "Elimina definitivamente" : "Sposta nel cestino")).disabled(none)
            MoveMenu(ids: ids).disabled(none || inSpace)
            SpaceMenu(ids: ids).disabled(none)
        }
        ToolbarItemGroup {
            Button { model.toggleRead(ids) } label: { Label("Letto / non letto", systemImage: "envelope.badge") }.help("Segna come letto o non letto").disabled(none)
            Button { model.toggleFlag(ids) } label: { Label("Contrassegna", systemImage: "flag") }.help("Contrassegna").disabled(none)
        }
        ToolbarItem {
            Button { model.refresh() } label: {
                if model.syncing.isEmpty { Label("Aggiorna", systemImage: "arrow.clockwise") } else { ProgressView().controlSize(.small) }
            }
            .help("Controlla la posta (⌘R)")
        }
    }
}

struct MoveMenu: View {
    @Environment(AppModel.self) private var model
    let ids: Set<String>

    var body: some View {
        let accountIDs = Set(model.messages.filter { ids.contains($0.id) }.map(\.accountID))
        Menu {
            if accountIDs.count == 1, let accountID = accountIDs.first {
                ForEach(model.folders(of: accountID)) { f in
                    Button { model.move(ids, to: f) } label: { Label(f.name, systemImage: f.role.icon) }
                }
            } else {
                Text("Seleziona messaggi di un solo account")
            }
        } label: {
            Label("Sposta", systemImage: "folder")
        }
        .help("Sposta in un'altra cartella")
    }
}

struct SpaceMenu: View {
    @Environment(AppModel.self) private var model
    let ids: Set<String>

    var body: some View {
        Menu {
            if model.spaces.isEmpty {
                Text("Nessuno spazio: creane uno dalla barra laterale")
            } else {
                ForEach(model.spaces) { space in
                    Button { model.add(ids, to: space) } label: { Label(space.name, systemImage: "square.stack.3d.up") }
                }
            }
        } label: {
            Label("Salva in uno spazio", systemImage: "square.stack.3d.up")
        }
        .help("Salva una copia locale in uno spazio")
    }
}

struct WelcomeView: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        VStack(spacing: 18) {
            LogoMark(size: 22)
            Text("Benvenuto in Inbooox").font(.system(size: 30, weight: .bold))
            Text("La tua posta, il tuo calendario e i tuoi contatti in un'unica finestra.\nCon un archivio locale per conservare e ripristinare anche la posta più vecchia.")
                .multilineTextAlignment(.center).foregroundStyle(.secondary).frame(maxWidth: 460)
            HStack(spacing: 12) {
                Button("Aggiungi un account") { model.showAccountEditor = true }
                    .prominent().controlSize(.large)
                Button("Prova con l'account demo") { model.addDemoAccount() }.controlSize(.large)
            }
            .padding(.top, 6)
            Button("Ho già un archivio Inbooox…") {
                let panel = NSOpenPanel()
                panel.canChooseDirectories = true
                panel.canChooseFiles = false
                panel.message = "Scegli la cartella del tuo archivio Inbooox."
                if panel.runModal() == .OK, let url = panel.url { model.setBackupRoot(url); model.module = .backup }
            }
            .buttonStyle(.link)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(.background)
        .toolbar { ToolbarItem(placement: .principal) { ModuleSwitcher().frame(width: 200).padding(.top, 4) } }
    }
}

struct MailSidebar: View {
    @Environment(AppModel.self) private var model
    @State private var naming: Naming?
    @State private var name = ""

    private enum Naming: Identifiable {
        case newSpace, renameSpace(MailSpace), newFolder(Account)
        var id: String {
            switch self {
            case .newSpace: return "new-space"
            case .renameSpace(let s): return "rename-" + s.id
            case .newFolder(let a): return "folder-" + a.id
            }
        }
        var title: String {
            switch self {
            case .newSpace: return "Nuovo spazio"
            case .renameSpace: return "Rinomina spazio"
            case .newFolder(let a): return "Nuova cartella in \(a.name)"
            }
        }
    }

    private func row(_ title: String, _ icon: String, count: Int, tint: Color? = nil) -> some View {
        Label { Text(title).lineLimit(1) } icon: { Image(systemName: icon).foregroundStyle(Theme.accent) }
            .badge(count)
    }

    /// Se il messaggio trascinato fa parte della selezione, agisce su tutta la selezione.
    private func resolve(_ dragged: [String]) -> Set<String> {
        let d = Set(dragged)
        return d.isSubset(of: model.selectedIDs) ? model.selectedIDs : d
    }

    private func commit() {
        let clean = name.trimmingCharacters(in: .whitespaces)
        guard !clean.isEmpty, let naming else { return }
        switch naming {
        case .newSpace: model.save(space: MailSpace(name: clean, colorIndex: model.spaces.count + 1))
        case .renameSpace(var s): s.name = clean; model.save(space: s)
        case .newFolder(let account): model.createFolder(named: clean, in: account)
        }
    }

    private func sectionHeader(_ title: String, help: String, action: @escaping () -> Void) -> some View {
        HStack(spacing: 6) {
            Text(title)
            Spacer()
            Button(action: action) { Image(systemName: "plus").font(.system(size: 11, weight: .semibold)).frame(width: 20, height: 20).contentShape(Rectangle()) }
                .buttonStyle(.plain).foregroundStyle(.secondary).help(help).accessibilityLabel(help)
        }
    }

    var body: some View {
        @Bindable var model = model
        let inboxUnread = model.folders.filter { $0.role == .inbox }.map(\.unread).reduce(0, +)
        List(selection: $model.selection) {
            Section("Preferiti") {
                row("Posta in arrivo", "tray.2", count: inboxUnread).tag(MailboxSelection.unified(.inbox))
                row("Contrassegnati", "flag", count: 0).tag(MailboxSelection.unified(.flagged))
                row("Non letti", "envelope.badge", count: 0).tag(MailboxSelection.unified(.unread))
                row("Cestino", "trash", count: 0).tag(MailboxSelection.unified(.trash))
                row("Tracciati", "checkmark.message", count: 0).tag(MailboxSelection.unified(.tracked))
            }
            Section {
                ForEach(model.spaces) { space in
                    row(space.name, "square.stack.3d.up", count: model.spaceCounts[space.id] ?? 0, tint: Theme.color(space.colorIndex))
                        .tag(MailboxSelection.space(space.id))
                        .dropDestination(for: String.self) { ids, _ in model.add(resolve(ids), to: space); return true }
                        .contextMenu {
                            Button("Rinomina…") { name = space.name; naming = .renameSpace(space) }
                            Button("Elimina spazio", role: .destructive) { model.delete(space: space) }
                        }
                }
                if model.spaces.isEmpty {
                    Button { name = ""; naming = .newSpace } label: {
                        Label("Crea il primo spazio", systemImage: "plus.circle").font(.callout).foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                }
            } header: {
                sectionHeader("Spazi", help: "Nuovo spazio") { name = ""; naming = .newSpace }
            }
            ForEach(model.accounts) { account in
                Section {
                    ForEach(model.folders(of: account.id)) { f in
                        row(f.name, f.role.icon, count: f.unread, tint: Theme.color(account.colorIndex))
                            .tag(MailboxSelection.folder(f.id))
                            .dropDestination(for: String.self) { ids, _ in model.move(resolve(ids), to: f); return true }
                    }
                } header: {
                    HStack(spacing: 6) {
                        Circle().fill(Theme.color(account.colorIndex)).frame(width: 7, height: 7)
                        sectionHeader(account.name, help: "Nuova cartella in \(account.name)") { name = ""; naming = .newFolder(account) }
                        if model.syncing.contains(account.id) { ProgressView().controlSize(.mini) }
                    }
                }
            }
        }
        .listStyle(.sidebar)
        .safeAreaInset(edge: .top, spacing: 0) { ModuleSwitcher() }
        .alert(naming?.title ?? "", isPresented: Binding(get: { naming != nil }, set: { if !$0 { naming = nil } })) {
            TextField("Nome", text: $name)
            Button("Annulla", role: .cancel) {}
            Button("Salva") { commit() }
        }
    }
}

struct MessageList: View {
    @Environment(AppModel.self) private var model

    private var isUnified: Bool { if case .unified = model.selection { return true } else { return !model.searchText.isEmpty } }
    private var isSpace: Bool { if case .space = model.selection { return true } else { return false } }

    var body: some View {
        @Bindable var model = model
        VStack(spacing: 0) {
            if model.showsFocusFilter && model.searchText.isEmpty {
                CategoryPills(selection: $model.focus).padding(.horizontal, 12).padding(.vertical, 8)
                Divider()
            }
            if model.isTrashSelected && model.searchText.isEmpty && !model.messages.isEmpty {
                HStack(spacing: 8) {
                    Text("I messaggi restano qui finché non svuoti il cestino.").font(.callout).foregroundStyle(.secondary)
                    Spacer(minLength: 4)
                    Button("Svuota cestino…", role: .destructive) { model.confirmEmptyTrash = true }.controlSize(.small)
                }
                .padding(.horizontal, 12).padding(.vertical, 7)
                Divider()
            }
            if model.messages.isEmpty {
                ContentUnavailableView(model.searchText.isEmpty ? "Nessun messaggio" : "Nessun risultato",
                                       systemImage: model.searchText.isEmpty ? "tray" : "magnifyingglass",
                                       description: Text(!model.searchText.isEmpty ? "Prova con altre parole."
                                                         : (isSpace ? "Trascina qui i messaggi, oppure usa \"Salva in uno spazio\" nella barra in alto." : "Qui non c'è ancora posta.")))
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List(selection: $model.selectedIDs) {
                    ForEach(model.messages) { m in
                        MessageRow(message: m, accountColor: isUnified ? model.account(m.accountID).map { Theme.color($0.colorIndex) } : nil,
                                   tracking: model.tracked.isEmpty ? nil : model.tracking(for: m.messageID))
                            .tag(m.id)
                            .draggable(m.id)
                    }
                    if model.canLoadMore {
                        Button("Carica altri messaggi") { model.loadMore() }
                            .buttonStyle(.link).frame(maxWidth: .infinity).padding(.vertical, 6)
                    }
                }
                .listStyle(.inset)
                .contextMenu(forSelectionType: String.self) { ids in
                    if !ids.isEmpty {
                        Button("Segna come letto / non letto") { model.toggleRead(ids) }
                        Button("Contrassegna / togli contrassegno") { model.toggleFlag(ids) }
                        Divider()
                        if !isSpace {
                            Button("Archivia") { model.archive(ids) }
                            MoveMenu(ids: ids)
                        }
                        SpaceMenu(ids: ids)
                        Divider()
                        if model.anyInTrash(ids) {
                            Button("Rimetti in Posta in arrivo") { model.restoreFromTrash(ids) }
                            Button("Elimina definitivamente…", role: .destructive) { model.trash(ids) }
                        } else {
                            Button(isSpace ? "Rimuovi dallo spazio" : "Sposta nel cestino", role: .destructive) { model.trash(ids) }
                        }
                    }
                }
                .onDeleteCommand { model.trash(model.selectedIDs) }
            }
        }
        .background(.background)
    }
}

/// Riga della lista, impaginata come in Mail: punto di non letto, mittente e data, oggetto, anteprima.
struct MessageRow: View {
    let message: MessageSummary
    let accountColor: Color?
    var tracking: TrackedMessage? = nil

    var body: some View {
        let unread = !message.flags.contains(.seen)
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Circle().fill(unread ? Theme.accent : Color.clear).frame(width: 9, height: 9)
                .accessibilityLabel(unread ? "Non letto" : "")
            VStack(alignment: .leading, spacing: 2) {
                HStack(alignment: .firstTextBaseline, spacing: 5) {
                    Text(message.from.display.isEmpty ? "(mittente sconosciuto)" : message.from.display)
                        .font(.headline).lineLimit(1)
                    Spacer(minLength: 4)
                    if message.flags.contains(.answered) {
                        Image(systemName: "arrowshape.turn.up.left.fill").font(.caption2).foregroundStyle(.secondary).accessibilityLabel("Risposto")
                    }
                    if let tracking { TrackingBadge(tracking: tracking) }
                    if message.hasAttachments {
                        Image(systemName: "paperclip").font(.caption2).foregroundStyle(.secondary).accessibilityLabel("Con allegati")
                    }
                    if message.flags.contains(.flagged) {
                        Image(systemName: "flag.fill").font(.caption2).foregroundStyle(.orange).accessibilityLabel("Contrassegnato")
                    }
                    Text(Format.list(message.date)).font(.subheadline).foregroundStyle(.secondary)
                }
                Text(message.subject.isEmpty ? "(senza oggetto)" : message.subject).font(.body).lineLimit(1)
                if !message.snippet.isEmpty {
                    Text(message.snippet).font(.callout).foregroundStyle(.secondary).lineLimit(2)
                }
            }
        }
        .padding(.vertical, 5)
    }
}

struct ReaderPane: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Group {
            if model.selectedIDs.count > 1 {
                ContentUnavailableView("\(model.selectedIDs.count) messaggi selezionati", systemImage: "square.stack",
                                       description: Text("Usa la barra in alto per archiviarli, spostarli o eliminarli insieme."))
            } else if let opened = model.opened {
                MessageReader(opened: opened).id(opened.summary.id)
            } else if model.isLoadingMessage {
                ProgressView("Scarico il messaggio…")
            } else {
                VStack(spacing: 14) {
                    LogoMark(size: 16)
                    Text("Nessun messaggio selezionato").font(.title3).foregroundStyle(.secondary)
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .windowBackgroundColor))
    }
}

// MARK: - Ricevute dei messaggi inviati

extension ReceiptKind {
    var icon: String {
        switch self {
        case .read: return "envelope.open.fill"
        case .delivered: return "checkmark.circle.fill"
        case .delayed: return "clock.badge.exclamationmark"
        case .failed: return "exclamationmark.triangle.fill"
        case .deleted: return "trash"
        }
    }

    var color: Color {
        switch self {
        case .read: return Theme.accent
        case .delivered: return .secondary
        case .delayed: return .orange
        case .failed: return .red
        case .deleted: return .secondary
        }
    }
}

/// Icona dello stato di un messaggio inviato con ricevuta.
struct TrackingBadge: View {
    let tracking: TrackedMessage

    var body: some View {
        let kind = tracking.overall
        let text = kind.map { k in k == .read || tracking.readCount == 0 ? k.title : "Letto da \(tracking.readCount) su \(tracking.recipients.count)" } ?? "In attesa di ricevuta"
        Image(systemName: kind?.icon ?? (tracking.readCount > 0 ? "envelope.open" : "clock"))
            .font(.caption2).foregroundStyle(kind?.color ?? .secondary)
            .help(text).accessibilityLabel(text)
    }
}

/// Stato per ogni destinatario, mostrato sopra un messaggio inviato.
struct TrackingCard: View {
    @Environment(AppModel.self) private var model
    let tracking: TrackedMessage

    private func name(_ email: String) -> String {
        let n = model.contacts.first { $0.email.lowercased() == email }?.name ?? ""
        return n.isEmpty ? email : "\(n) · \(email)"
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(requested).font(.caption.weight(.semibold)).foregroundStyle(.secondary)
            ForEach(tracking.recipients, id: \.self) { r in
                let status = tracking.status(of: r)
                HStack(spacing: 8) {
                    Image(systemName: status?.kind.icon ?? "clock").foregroundStyle(status?.kind.color ?? .secondary).frame(width: 18)
                    Text(name(r)).lineLimit(1)
                    Spacer(minLength: 8)
                    Text(status.map { "\($0.kind.title) · \(Format.list($0.date)) \(Format.time($0.date))" } ?? "In attesa")
                        .foregroundStyle(.secondary)
                }
                .font(.callout)
            }
        }
        .padding(.horizontal, 20).padding(.vertical, 10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Theme.accent.opacity(0.07))
    }

    private var requested: String {
        switch (tracking.askedRead, tracking.askedDelivery) {
        case (true, true): return "RICEVUTA DI CONSEGNA E CONFERMA DI LETTURA RICHIESTE"
        case (true, false): return "CONFERMA DI LETTURA RICHIESTA"
        default: return "RICEVUTA DI CONSEGNA RICHIESTA"
        }
    }
}

/// Tutti i messaggi inviati chiedendo una ricevuta, con il loro stato.
struct TrackedList: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        if model.tracked.isEmpty {
            ContentUnavailableView("Nessun messaggio tracciato", systemImage: "checkmark.message",
                                   description: Text("Quando invii un messaggio chiedendo la conferma di lettura o la ricevuta di consegna (Opzioni nella finestra del messaggio, o Impostazioni › Composizione per farlo sempre), lo trovi qui con il suo stato."))
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else {
            List(selection: $model.trackedSelection) {
                ForEach(model.tracked) { t in
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Image(systemName: t.overall?.icon ?? "clock").foregroundStyle(t.overall?.color ?? .secondary).frame(width: 16)
                        VStack(alignment: .leading, spacing: 2) {
                            HStack {
                                Text(t.subject.isEmpty ? "(senza oggetto)" : t.subject).font(.headline).lineLimit(1)
                                Spacer(minLength: 4)
                                Text(Format.list(t.sentAt)).font(.subheadline).foregroundStyle(.secondary)
                            }
                            Text(t.recipients.joined(separator: ", ")).font(.callout).foregroundStyle(.secondary).lineLimit(1)
                            Text(summary(t)).font(.caption).foregroundStyle(t.overall?.color ?? .secondary)
                        }
                    }
                    .padding(.vertical, 4)
                    .tag(t.id)
                    .contextMenu { Button("Smetti di tracciare") { model.forgetTracking(t.id) } }
                }
            }
            .listStyle(.inset)
        }
    }

    private func summary(_ t: TrackedMessage) -> String {
        let n = t.recipients.count
        if t.readCount == n { return n == 1 ? "Letto" : "Letto da tutti" }
        if t.readCount > 0 { return "Letto da \(t.readCount) su \(n)" }
        return t.overall?.title ?? "In attesa di ricevuta"
    }
}

struct TrackedDetail: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Group {
            if let id = model.trackedSelection, let t = model.tracked.first(where: { $0.id == id }) {
                ScrollView {
                    VStack(alignment: .leading, spacing: 0) {
                        VStack(alignment: .leading, spacing: 4) {
                            Text(t.subject.isEmpty ? "(senza oggetto)" : t.subject).font(.title2.weight(.semibold))
                            Text("Inviato \(Format.long(t.sentAt))\(model.account(t.accountID).map { " da " + $0.email } ?? "")")
                                .foregroundStyle(.secondary)
                        }
                        .padding(20)
                        TrackingCard(tracking: t)
                        Text("La conferma di lettura arriva solo se il programma del destinatario la supporta e lui accetta di inviarla: Gmail, iCloud e molte app la ignorano. La ricevuta di consegna dipende dal server di posta.")
                            .font(.caption).foregroundStyle(.secondary).padding(20)
                        Button("Smetti di tracciare") { model.forgetTracking(t.id) }.padding(.horizontal, 20)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
            } else {
                VStack(spacing: 14) {
                    LogoMark(size: 16)
                    Text("Scegli un messaggio tracciato").font(.title3).foregroundStyle(.secondary)
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .windowBackgroundColor))
    }
}
