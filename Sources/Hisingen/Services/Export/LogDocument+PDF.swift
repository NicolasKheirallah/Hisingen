import AppKit
import CoreText
@testable import HisingenDomain
@testable import HisingenSupport

extension LogDocument {
    private static let page = CGSize(width: 595.28, height: 841.89)
    private static let margin: CGFloat = 48
    private static let ink = NSColor.black
    private static let muted = NSColor(calibratedWhite: 0.35, alpha: 1)
    private static let rule = NSColor(calibratedWhite: 0.85, alpha: 1)

    private static func font(_ size: CGFloat, bold: Bool = false) -> NSFont {
        NSFont(name: bold ? "HelveticaNeue-Medium" : "HelveticaNeue", size: size) ?? .systemFont(ofSize: size, weight: bold ? .medium : .regular)
    }

    /// A4, with the column headings repeated on every page a table runs over to.
    func pdfData() -> Data {
        let data = NSMutableData()
        var box = CGRect(origin: .zero, size: Self.page)
        guard let consumer = CGDataConsumer(data: data),
              let context = CGContext(consumer: consumer, mediaBox: &box, [kCGPDFContextTitle as CFString: title] as CFDictionary)
        else { return Data() }
        var pen = Pen(context: context)
        pen.beginPage()
        pen.text(title, size: 20, bold: true, advance: 26)
        for line in details { pen.text(line, size: 10, color: Self.muted, advance: 14) }
        pen.space(12)
        for section in sections { draw(section, with: &pen) }
        if let footnote { pen.paragraph(footnote) }
        pen.endPage()
        context.closePDF()
        return data as Data
    }

    private func draw(_ section: Section, with pen: inout Pen) {
        let widths = Self.columnWidths(section, total: Self.page.width - Self.margin * 2)
        let hasHeadings = section.columns.contains { !$0.title.isEmpty }
        if pen.remaining < 70 { pen.nextPage() }
        if let title = section.title { pen.text(title, size: 12, bold: true, advance: 20) }
        func headings(_ pen: inout Pen) {
            guard hasHeadings else { return }
            pen.row(section.columns.map(\.title), columns: section.columns, widths: widths, size: 9, color: Self.muted)
        }
        headings(&pen)
        for row in section.rows {
            if pen.remaining < 24 { pen.nextPage(); headings(&pen) }
            pen.row(row, columns: section.columns, widths: widths, size: 10)
        }
        if let total = section.total {
            if pen.remaining < 24 { pen.nextPage() }
            pen.row(total, columns: section.columns, widths: widths, size: 10, bold: true)
        }
        pen.space(14)
    }

    /// Each column as wide as its longest cell, the first one taking what is left.
    static func columnWidths(_ section: Section, total: CGFloat) -> [CGFloat] {
        let cells = [section.columns.map(\.title)] + section.rows + (section.total.map { [$0] } ?? [])
        var widths = section.columns.indices.map { index in
            (cells.compactMap { $0.indices.contains(index) ? NSAttributedString(string: $0[index], attributes: [.font: font(10, bold: true)]).size().width : nil }.max() ?? 0) + 14
        }
        guard !widths.isEmpty else { return [] }
        let others = widths.dropFirst().reduce(0, +)
        // The first column keeps at least a third, and the others share what remains.
        let scale = min(1, total * 2 / 3 / max(others, 1))
        for index in widths.indices.dropFirst() { widths[index] *= scale }
        widths[0] = total - widths.dropFirst().reduce(0, +)
        return widths
    }

    /// Walks down the page. PDF coordinates start at the bottom.
    private struct Pen {
        let context: CGContext
        var y: CGFloat = 0

        var remaining: CGFloat { y - LogDocument.margin }

        mutating func beginPage() {
            context.beginPDFPage(nil)
            y = LogDocument.page.height - LogDocument.margin
        }

        func endPage() { context.endPDFPage() }

        mutating func nextPage() { endPage(); beginPage() }

        mutating func space(_ amount: CGFloat) { y -= amount }

        mutating func text(_ string: String, size: CGFloat, bold: Bool = false, color: NSColor = LogDocument.ink, advance: CGFloat) {
            draw(string, x: LogDocument.margin, width: LogDocument.page.width - LogDocument.margin * 2, size: size, bold: bold, color: color, trailing: false)
            y -= advance
        }

        mutating func paragraph(_ string: String) {
            if remaining < 30 { nextPage() }
            text(string, size: 8.5, color: LogDocument.muted, advance: 12)
        }

        mutating func row(_ cells: [String], columns: [Column], widths: [CGFloat], size: CGFloat, bold: Bool = false, color: NSColor = LogDocument.ink) {
            var x = LogDocument.margin
            for (index, cell) in cells.enumerated() where index < widths.count {
                draw(cell, x: x, width: widths[index] - 8, size: size, bold: bold, color: color, trailing: columns[index].isNumber)
                x += widths[index]
            }
            context.setStrokeColor(LogDocument.rule.cgColor)
            context.setLineWidth(0.5)
            context.move(to: CGPoint(x: LogDocument.margin, y: y - 6))
            context.addLine(to: CGPoint(x: LogDocument.page.width - LogDocument.margin, y: y - 6))
            context.strokePath()
            y -= 18
        }

        private func draw(_ string: String, x: CGFloat, width: CGFloat, size: CGFloat, bold: Bool, color: NSColor, trailing: Bool) {
            guard !string.isEmpty else { return }
            let attributes: [NSAttributedString.Key: Any] = [.font: LogDocument.font(size, bold: bold), .foregroundColor: color]
            let full = CTLineCreateWithAttributedString(NSAttributedString(string: string, attributes: attributes))
            let dots = CTLineCreateWithAttributedString(NSAttributedString(string: "…", attributes: attributes))
            let line = CTLineCreateTruncatedLine(full, Double(width), .end, dots) ?? full
            let length = CGFloat(CTLineGetTypographicBounds(line, nil, nil, nil))
            context.textPosition = CGPoint(x: trailing ? x + width - length : x, y: y)
            CTLineDraw(line, context)
        }
    }
}
