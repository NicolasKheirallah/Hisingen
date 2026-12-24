import SwiftUI

/// How the Log fills a dashboard window wide enough for two columns. The menu bar panel never is.
enum LogColumns {
    /// Two columns of the narrowest panel, measured in text like the panel's other breakpoints.
    static let minimumReadingWidth: CGFloat = 920
    /// Past this the lines and charts only stretch, so the page stays centred instead.
    static let maximumWidth: CGFloat = 1_400
    /// A single card with nothing to stand beside keeps the widest panel's measure.
    static let singleWidth = PanelLayout.maximumWidth

    static func fits(_ width: CGFloat, textScale: CGFloat) -> Bool {
        width / max(textScale, 0.1) >= minimumReadingWidth
    }

    /// Roughly how tall a card is next to the others, so a long report counts for more than a short table.
    static func weight(of sectionID: String) -> Int {
        switch sectionID {
        case "reports": 12
        case "year-review": 7
        case "month", "monthly-mileage": 3
        case "limits": 2
        default: 4
        }
    }

    /// Deals cards out in reading order, each to the column that is shorter so far.
    static func balanced(_ weights: [Int]) -> (leading: [Int], trailing: [Int]) {
        var columns = (leading: [Int](), trailing: [Int]())
        var heights = (leading: 0, trailing: 0)
        for (index, weight) in weights.enumerated() {
            if heights.leading <= heights.trailing {
                columns.leading.append(index)
                heights.leading += weight
            } else {
                columns.trailing.append(index)
                heights.trailing += weight
            }
        }
        return columns
    }
}
