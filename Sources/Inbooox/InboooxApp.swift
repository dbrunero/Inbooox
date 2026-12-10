import SwiftUI
import AppKit
import UniformTypeIdentifiers
import InboooxCore

/// Riceve i file .eml aperti dal Finder ("Apri con", doppio clic) e li passa all'app.
final class AppDelegate: NSObject, NSApplicationDelegate {
    var onOpen: (([URL]) -> Void)?
    private var pending: [URL] = []

    func application(_ application: NSApplication, open urls: [URL]) {
        let emls = urls.filter { $0.pathExtension.lowercased() == "eml" }
        if let onOpen { onOpen(emls) } else { pending += emls }
    }

    func connect(_ handler: @escaping ([URL]) -> Void) {
        onOpen = handler
        if !pending.isEmpty { handler(pending); pending = [] }
    }
}

@main
struct InboooxApp: App {
    @State private var model = AppModel()
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate

    var body: some Scene {
        Window("Inbooox", id: "main") {
            RootView().environment(model).tint(Theme.accent).id(model.accentHex)
                .modifier(EMLOpener(model: model, delegate: delegate))
        }
        .defaultSize(width: 1320, height: 800)
        .commands {
            CommandGroup(replacing: .newItem) {
                NewMessageCommand(model: model)
                Button("Apri messaggio .eml…") { EMLOpener.choose(model: model) }.keyboardShortcut("o")
            }
            CommandMenu("Casella") {
                Button("Controlla la posta") { model.refresh() }.keyboardShortcut("r")
                Divider()
                ForEach(Array(Module.allCases.enumerated()), id: \.offset) { index, module in
                    Button(module.title) { model.module = module }
                        .keyboardShortcut(KeyEquivalent(Character("\(index + 1)")))
                }
            }
        }

        WindowGroup("Nuovo messaggio", id: "compose", for: UUID.self) { $draftID in
            ComposeView(draftID: draftID).environment(model).tint(Theme.accent)
        }
        .defaultSize(width: 740, height: 620)

        WindowGroup("Messaggio", id: "eml", for: URL.self) { $url in
            EMLWindow(url: url).environment(model).tint(Theme.accent)
        }
        .defaultSize(width: 860, height: 720)

        Settings {
            SettingsView().environment(model).tint(Theme.accent)
        }
    }
}

private struct NewMessageCommand: View {
    @Environment(\.openWindow) private var openWindow
    let model: AppModel

    var body: some View {
        Button("Nuovo messaggio") {
            if let id = model.newDraft() { openWindow(id: "compose", value: id) }
        }
        .keyboardShortcut("n")
    }
}

/// Apre in una finestra propria i file .eml in coda.
private struct EMLOpener: ViewModifier {
    @Environment(\.openWindow) private var openWindow
    let model: AppModel
    let delegate: AppDelegate

    static func choose(model: AppModel) {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        panel.canChooseDirectories = false
        panel.allowedContentTypes = [UTType(filenameExtension: "eml") ?? .data]
        panel.message = "Scegli uno o più messaggi .eml da aprire"
        if panel.runModal() == .OK { model.filesToOpen += panel.urls }
    }

    private func drain() {
        let urls = model.filesToOpen
        guard !urls.isEmpty else { return }
        model.filesToOpen = []
        for url in urls { openWindow(id: "eml", value: url) }
    }

    func body(content: Content) -> some View {
        content
            .onAppear {
                delegate.connect { urls in model.filesToOpen += urls }
                drain()
            }
            .onChange(of: model.filesToOpen) { _, _ in drain() }
    }
}

/// Un messaggio .eml aperto da file: lettura, allegati, risposta e copia nell'archivio.
struct EMLWindow: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    let url: URL?
    @State private var parsed: ParsedMessage?
    @State private var failed = false

    var body: some View {
        Group {
            if let parsed {
                MessageContent(parsed: parsed)
            } else if failed {
                ContentUnavailableView("Impossibile aprire il messaggio", systemImage: "envelope.badge.shield.half.filled",
                                       description: Text("Il file non esiste più o non è un messaggio di posta."))
            } else {
                ProgressView()
            }
        }
        .frame(minWidth: 560, minHeight: 420)
        .background(Color(nsColor: .windowBackgroundColor))
        .navigationTitle(parsed.map { $0.subject.isEmpty ? "(senza oggetto)" : $0.subject } ?? (url?.lastPathComponent ?? "Messaggio"))
        .navigationSubtitle(url?.lastPathComponent ?? "")
        .task(id: url) {
            guard let url, let data = try? Data(contentsOf: url), !data.isEmpty else { failed = true; return }
            parsed = ParsedMessage(raw: data)
        }
        .toolbar {
            if let parsed, let url {
                ToolbarItemGroup {
                    Button { reply(parsed, kind: .reply) } label: { Label("Rispondi", systemImage: "arrowshape.turn.up.left") }
                        .help("Rispondi").disabled(model.accounts.isEmpty)
                    Button { reply(parsed, kind: .forward) } label: { Label("Inoltra", systemImage: "arrowshape.turn.up.right") }
                        .help("Inoltra").disabled(model.accounts.isEmpty)
                    Button { model.importMail(from: [url]) } label: { Label("Salva nell'archivio", systemImage: "archivebox") }
                        .help("Copia questo messaggio nell'archivio di Inbooox")
                    Button { NSWorkspace.shared.activateFileViewerSelecting([url]) } label: { Label("Mostra nel Finder", systemImage: "folder") }
                        .help("Mostra il file nel Finder")
                }
            }
        }
    }

    private func reply(_ parsed: ParsedMessage, kind: AppModel.ReplyKind) {
        if let id = model.replyDraft(kind, to: parsed) { openWindow(id: "compose", value: id) }
    }
}
