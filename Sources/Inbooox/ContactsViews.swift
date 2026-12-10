import SwiftUI
import AppKit
import InboooxCore

struct ContactsModule: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    @State private var selectedID: String?
    @State private var search = ""
    @State private var showSuggested = true
    @State private var editing = Contact(name: "", email: "")

    private var list: [Contact] {
        let q = search.trimmingCharacters(in: .whitespaces).lowercased()
        return model.contacts.filter { c in
            if !showSuggested, c.isAuto { return false }
            return q.isEmpty || c.name.lowercased().contains(q) || c.email.lowercased().contains(q) || c.company.lowercased().contains(q)
        }
    }

    private func add() {
        let c = Contact(name: "Nuovo contatto", email: "")
        model.save(contact: c)
        selectedID = c.id
    }

    private func importFile() {
        let panel = NSOpenPanel()
        panel.message = "Scegli un file .vcf"
        if panel.runModal() == .OK, let url = panel.url, let data = try? Data(contentsOf: url) { model.importContacts(from: data) }
    }

    private func exportFile() {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "Contatti Inbooox.vcf"
        if panel.runModal() == .OK, let url = panel.url {
            do { try VCard.export(list).write(to: url, atomically: true, encoding: .utf8); model.say("Esportati \(list.count) contatti.") }
            catch { model.report(error) }
        }
    }

    var body: some View {
        let contacts = list
        NavigationSplitView {
            VStack(spacing: 0) {
                VStack(alignment: .leading, spacing: 8) {
                    TextField("Cerca", text: $search).textFieldStyle(.roundedBorder)
                    Toggle("Mostra quelli raccolti dalla posta", isOn: $showSuggested).toggleStyle(.checkbox).font(.caption)
                }
                .padding(.horizontal, 12).padding(.vertical, 10)
                Divider()
                if contacts.isEmpty {
                    ContentUnavailableView("Nessun contatto", systemImage: "person.2",
                                           description: Text("I mittenti della tua posta compariranno qui da soli."))
                } else {
                    List(selection: $selectedID) {
                        ForEach(contacts) { c in
                            HStack(spacing: 9) {
                                Avatar(name: c.display, seed: c.email.isEmpty ? c.name : c.email, size: 30)
                                VStack(alignment: .leading, spacing: 1) {
                                    Text(c.display).font(.system(size: 13, weight: .medium)).lineLimit(1)
                                    if !c.name.isEmpty, !c.email.isEmpty { Text(c.email).font(.caption).foregroundStyle(.secondary).lineLimit(1) }
                                }
                                Spacer(minLength: 0)
                                if c.isAuto { Image(systemName: "sparkles").font(.caption2).foregroundStyle(.tertiary).help("Raccolto dalla posta") }
                            }
                            .padding(.vertical, 2).tag(c.id)
                        }
                    }
                    .listStyle(.sidebar)
                }
            }
            .safeAreaInset(edge: .top, spacing: 0) { ModuleSwitcher() }
            .navigationSplitViewColumnWidth(min: 260, ideal: 300, max: 400)
        } detail: {
            Group {
                if selectedID != nil, model.contacts.contains(where: { $0.id == selectedID }) {
                    detail
                } else {
                    VStack(spacing: 12) {
                        LogoMark(size: 16)
                        Text("Seleziona un contatto").foregroundStyle(.secondary)
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity).background(.background)
        }
        .navigationTitle("Contatti")
        .navigationSubtitle(contacts.count == 1 ? "1 contatto" : "\(contacts.count) contatti")
        .toolbar {
            ToolbarItemGroup {
                    Menu {
                        Button("Importa da file .vcf…") { importFile() }
                        Button("Esporta in .vcf…") { exportFile() }.disabled(contacts.isEmpty)
                    } label: { Image(systemName: "ellipsis.circle") }
                        .help("Importa o esporta")
                    Button { add() } label: { Image(systemName: "plus") }.help("Nuovo contatto")
            }
        }
        .onChange(of: selectedID) { _, id in
            if let c = model.contacts.first(where: { $0.id == id }) { editing = c }
        }
    }

    private var detail: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 14) {
                Avatar(name: editing.display, seed: editing.email.isEmpty ? editing.name : editing.email, size: 64)
                VStack(alignment: .leading, spacing: 3) {
                    Text(editing.display.isEmpty ? "Senza nome" : editing.display).font(.title.weight(.semibold))
                    if editing.isAuto { Text("Raccolto dalla posta: salvalo per tenerlo in rubrica.").font(.caption).foregroundStyle(.secondary) }
                }
                Spacer()
                Button {
                    if let id = model.newDraft(to: MailAddress(name: editing.name, email: editing.email).full) { openWindow(id: "compose", value: id) }
                } label: { Label("Scrivi", systemImage: "square.and.pencil") }
                    .disabled(editing.email.isEmpty)
            }
            Form {
                TextField("Nome", text: $editing.name)
                TextField("Email", text: $editing.email)
                TextField("Telefono", text: $editing.phone)
                TextField("Azienda", text: $editing.company)
                TextField("Note", text: $editing.notes, axis: .vertical).lineLimit(3...8)
            }
            .formStyle(.grouped).scrollDisabled(true).frame(maxWidth: 560)
            HStack {
                Button("Elimina", role: .destructive) { model.delete(contact: editing); selectedID = nil }
                Spacer()
                Button("Salva") {
                    var c = editing
                    c.isAuto = false
                    editing = c
                    model.save(contact: c)
                    model.say("Contatto salvato.")
                }
                .prominent()
            }
            .frame(maxWidth: 560)
            Spacer()
        }
        .padding(28).frame(maxWidth: .infinity, alignment: .leading)
    }
}
