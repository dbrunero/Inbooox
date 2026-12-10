import SwiftUI
import AppKit
import InboooxCore

private var italianCalendar: Calendar {
    var c = Calendar.current
    c.firstWeekday = 2
    c.locale = Locale(identifier: "it_IT")
    return c
}

struct CalendarModule: View {
    @Environment(AppModel.self) private var model
    @State private var anchor = Date()
    @State private var selectedDay = Calendar.current.startOfDay(for: Date())
    @State private var weekMode = false
    @State private var editing: CalendarEvent?

    private var cal: Calendar { italianCalendar }

    private var days: [Date] {
        if weekMode {
            let start = cal.dateInterval(of: .weekOfYear, for: selectedDay)?.start ?? selectedDay
            return (0..<7).compactMap { cal.date(byAdding: .day, value: $0, to: start) }
        }
        let monthStart = cal.dateInterval(of: .month, for: anchor)?.start ?? anchor
        let gridStart = cal.dateInterval(of: .weekOfYear, for: monthStart)?.start ?? monthStart
        return (0..<42).compactMap { cal.date(byAdding: .day, value: $0, to: gridStart) }
    }

    private func events(on day: Date) -> [CalendarEvent] {
        model.events.filter { $0.occurs(on: day, calendar: cal) }.sorted { ($0.allDay ? 0 : 1, $0.start) < ($1.allDay ? 0 : 1, $1.start) }
    }

    private func step(_ direction: Int) {
        if weekMode {
            selectedDay = cal.date(byAdding: .day, value: 7 * direction, to: selectedDay) ?? selectedDay
            anchor = selectedDay
        } else {
            anchor = cal.date(byAdding: .month, value: direction, to: anchor) ?? anchor
        }
    }

    private func newEvent() {
        let hour = cal.component(.hour, from: Date()) + 1
        let start = cal.date(bySettingHour: min(hour, 22), minute: 0, second: 0, of: selectedDay) ?? selectedDay
        editing = CalendarEvent(id: "", title: "", start: start, end: start.addingTimeInterval(3600))
    }

    private func importFile() {
        let panel = NSOpenPanel()
        panel.message = "Scegli un file .ics"
        if panel.runModal() == .OK, let url = panel.url, let data = try? Data(contentsOf: url) { model.importEvents(from: data) }
    }

    private func exportFile() {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "Calendario Inbooox.ics"
        if panel.runModal() == .OK, let url = panel.url {
            do { try ICS.export(model.events).write(to: url, atomically: true, encoding: .utf8); model.say("Calendario esportato.") }
            catch { model.report(error) }
        }
    }

    var body: some View {
        NavigationSplitView {
            agenda
                .safeAreaInset(edge: .top, spacing: 0) { ModuleSwitcher() }
                .navigationSplitViewColumnWidth(min: 240, ideal: 280, max: 360)
        } detail: {
            VStack(spacing: 0) {
                HStack(spacing: 0) {
                    ForEach(Array(cal.shortWeekdaySymbols.enumerated()).sorted { ($0.offset + 6) % 7 < ($1.offset + 6) % 7 }, id: \.offset) { _, name in
                        Text(name.uppercased()).font(.caption2.weight(.semibold)).foregroundStyle(.secondary).frame(maxWidth: .infinity)
                    }
                }
                .padding(.vertical, 6)
                Divider()
                grid
            }
            .background(.background)
        }
        .navigationTitle(Format.monthTitle(weekMode ? selectedDay : anchor))
        .navigationSubtitle("")
        .toolbar {
            ToolbarItemGroup {
                    Button("Oggi") { anchor = Date(); selectedDay = cal.startOfDay(for: Date()) }
                    ControlGroup {
                        Button { step(-1) } label: { Image(systemName: "chevron.left") }
                        Button { step(1) } label: { Image(systemName: "chevron.right") }
                    }
                    .fixedSize()
                    Picker("Vista", selection: $weekMode) {
                        Text("Mese").tag(false)
                        Text("Settimana").tag(true)
                    }
                    .pickerStyle(.segmented).labelsHidden().fixedSize()
                    Menu {
                        Button("Importa da file .ics…") { importFile() }
                        Button("Esporta tutto in .ics…") { exportFile() }.disabled(model.events.isEmpty)
                    } label: { Image(systemName: "ellipsis.circle") }
                        .help("Importa o esporta")
                    Button { newEvent() } label: { Label("Nuovo evento", systemImage: "plus") }.help("Nuovo evento")
            }
        }
        .sheet(item: $editing) { EventEditor(event: $0) }
    }

    private var grid: some View {
        let all = days
        let rows = all.chunked(7)
        return VStack(spacing: 0) {
            ForEach(Array(rows.enumerated()), id: \.offset) { _, week in
                HStack(spacing: 0) {
                    ForEach(week, id: \.self) { day in
                        DayCell(day: day, inMonth: weekMode || cal.isDate(day, equalTo: anchor, toGranularity: .month),
                                isToday: cal.isDateInToday(day), isSelected: cal.isDate(day, inSameDayAs: selectedDay),
                                events: events(on: day), limit: weekMode ? 14 : 3) { editing = $0 }
                            .contentShape(Rectangle())
                            .onTapGesture(count: 2) { selectedDay = day; newEvent() }
                            .onTapGesture { selectedDay = day }
                        if day != week.last { Divider() }
                    }
                }
                .frame(maxHeight: .infinity)
                Divider()
            }
        }
    }

    private var agenda: some View {
        let list = events(on: selectedDay)
        return VStack(alignment: .leading, spacing: 0) {
            PaneHeader(title: Format.dayTitle(selectedDay), subtitle: list.isEmpty ? "Nessun evento" : (list.count == 1 ? "1 evento" : "\(list.count) eventi")) { EmptyView() }
            Divider()
            if list.isEmpty {
                VStack(spacing: 8) {
                    Text("Giornata libera").foregroundStyle(.secondary)
                    Button("Aggiungi un evento") { newEvent() }.buttonStyle(.link)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ScrollView {
                    VStack(spacing: 8) {
                        ForEach(list) { e in
                            Button { editing = e } label: {
                                HStack(alignment: .top, spacing: 9) {
                                    RoundedRectangle(cornerRadius: 2).fill(Theme.color(e.colorIndex)).frame(width: 4)
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(e.title).font(.system(size: 13, weight: .semibold)).multilineTextAlignment(.leading)
                                        Text(e.allDay ? "Tutto il giorno" : "\(Format.time(e.start)) – \(Format.time(e.end))").font(.caption).foregroundStyle(.secondary)
                                        if !e.location.isEmpty { Label(e.location, systemImage: "mappin").font(.caption).foregroundStyle(.secondary) }
                                    }
                                    Spacer(minLength: 0)
                                }
                                .padding(9).frame(maxWidth: .infinity, alignment: .leading)
                                .background(Theme.color(e.colorIndex).opacity(0.09), in: RoundedRectangle(cornerRadius: 8))
                                .contentShape(Rectangle())
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .padding(12)
                }
            }
        }
    }
}

struct DayCell: View {
    let day: Date
    let inMonth: Bool
    let isToday: Bool
    let isSelected: Bool
    let events: [CalendarEvent]
    let limit: Int
    let open: (CalendarEvent) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            Text("\(Calendar.current.component(.day, from: day))")
                .font(.system(size: 12, weight: isToday ? .bold : .regular))
                .foregroundStyle(isToday ? Color.white : (inMonth ? Color.primary : Color.secondary.opacity(0.5)))
                .frame(width: 22, height: 22)
                .background(isToday ? Theme.accent : Color.clear, in: Circle())
            ForEach(events.prefix(limit)) { e in
                Button { open(e) } label: {
                    HStack(spacing: 4) {
                        if !e.allDay { Text(Format.time(e.start)).font(.system(size: 10)).foregroundStyle(.secondary) }
                        Text(e.title).font(.system(size: 10.5, weight: .medium)).lineLimit(1)
                        Spacer(minLength: 0)
                    }
                    .padding(.horizontal, 4).padding(.vertical, 1.5)
                    .background(Theme.color(e.colorIndex).opacity(e.allDay ? 0.28 : 0.13), in: RoundedRectangle(cornerRadius: 4))
                }
                .buttonStyle(.plain)
            }
            if events.count > limit { Text("+\(events.count - limit) altri").font(.system(size: 10)).foregroundStyle(.secondary) }
            Spacer(minLength: 0)
        }
        .padding(4)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(isSelected ? Theme.accent.opacity(0.07) : Color.clear)
    }
}

struct EventEditor: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State var event: CalendarEvent
    @State private var lastDay = Date()
    private var isNew: Bool { event.id.isEmpty }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(isNew ? "Nuovo evento" : "Modifica evento").font(.title2.weight(.semibold))
            Form {
                TextField("Titolo", text: $event.title)
                Toggle("Tutto il giorno", isOn: $event.allDay)
                if event.allDay {
                    DatePicker("Dal", selection: $event.start, displayedComponents: .date)
                    DatePicker("Al", selection: $lastDay, in: event.start..., displayedComponents: .date)
                } else {
                    DatePicker("Inizio", selection: $event.start)
                    DatePicker("Fine", selection: $event.end, in: event.start...)
                }
                TextField("Luogo", text: $event.location)
                TextField("Note", text: $event.notes, axis: .vertical).lineLimit(3...6)
                HStack {
                    Text("Colore")
                    Spacer()
                    ForEach(Theme.palette.indices, id: \.self) { i in
                        Circle().fill(Theme.color(i)).frame(width: 18, height: 18)
                            .overlay(Circle().strokeBorder(Color.primary.opacity(event.colorIndex == i ? 0.8 : 0), lineWidth: 2))
                            .onTapGesture { event.colorIndex = i }
                    }
                }
            }
            .formStyle(.grouped).scrollDisabled(true)
            HStack {
                if !isNew { Button("Elimina", role: .destructive) { model.delete(event: event); dismiss() } }
                Spacer()
                Button("Annulla") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Salva") {
                    var e = event
                    let cal = Calendar.current
                    if e.id.isEmpty { e.id = UUID().uuidString }
                    if e.allDay {
                        e.start = cal.startOfDay(for: e.start)
                        e.end = cal.date(byAdding: .day, value: 1, to: cal.startOfDay(for: max(lastDay, e.start))) ?? e.start
                    } else if e.end < e.start {
                        e.end = e.start.addingTimeInterval(3600)
                    }
                    if e.title.trimmingCharacters(in: .whitespaces).isEmpty { e.title = "(senza titolo)" }
                    model.save(event: e)
                    dismiss()
                }
                .prominent().keyboardShortcut(.defaultAction)
            }
        }
        .padding(22).frame(width: 460)
        .onAppear { lastDay = event.allDay ? event.end.addingTimeInterval(-86400) : event.start }
    }
}
