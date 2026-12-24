# Changelog

All notable changes to Hisingen are documented in this file. The project follows
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [4.0.0] - 2026-12-24

### Added

- **AI tools can be given read-only access.** `hisingen cli mcp` serves your charging plans, command outcomes, trips, totals and prices to a Model Context Protocol client, without names, VINs, places or private trips and with no way to send a command; it stays closed until you allow it under Privacy.

- **Each alert has its own delivery.** Choose whether it shows on the Mac, plays a sound, goes to
  your phone and arrives during quiet hours, or pick a ready-made set. Quiet hours now take
  minutes and days of the week, and alerts can be paused for an hour, four hours or until the
  morning.

- **You set the limits for three more alerts.** Slow charging takes a power and a time, service
  reminders take days and a distance, and convenience mode takes a number of minutes.

- **A desktop widget lists every car.** Each row shows the charge and how old the reading is, and marks readings older than a day.

- **Rules can set a charge target or charging current.** Off until you allow it, limited to supported values and read back from the car like any other command.

- **A rule can notify you, run a Shortcut or send a webhook instead of a command.** The webhook carries only the rule, the kind of start and the time, and each runs at most once in five minutes.

- **Rules can start when charging starts or stops, or the car is unlocked.** Only a change between two known readings counts.

- **Pause automations while you are away.** Settings, Automations can hold every rule, or the rules of one car, until a time you choose. Skipped actions are not run later, and rules you had switched off stay off.

- **Rules can ask for more than one thing.** A battery, cable or price rule can also require a place, a plugged cable, a battery level or cold weather, and it stays quiet, saying why, when a reading is missing or old.

- **Try your automation rules before you rely on them.** Check Your Rules plays the last day or month of stored readings against your rules without sending anything, and warns when two rules ask for opposite things at the same time.

- **Add a ready-made rule.** Each shows its car, timing and what it needs, and is added switched off.

- **A backup can be checked without restoring it.** Hisingen restores it into a temporary database, reads sample records, removes the temporary files and shows when a backup last passed.

- **Restoring a backup shows a preview first.** It lists schema compatibility, cars, sessions, readings and date range for the backup and for what it would replace. Cancelling leaves your data untouched.

- **Battery health can be read at a comparable temperature.** When a year of your car's own readings spans enough temperatures, the Log shows the figure at 20 °C beside the raw one; otherwise it says there is not enough data.

- **Compare estimated battery health with promised capacity.** Only for battery terms you checked against your contract, and never as a judgement on a claim.

- **Reconcile a bill with your charging.** History can import a CSV of your electricity bill with your own column mapping and duplicate detection, then list taxes, standing fees, missing intervals and energy with no charging session separately.

- **Split a reconciled bill by car and guest.** Each car and the guests get the energy and cost their sessions account for, taxes and fees can follow the energy, the rest stays listed as unassigned, and the rounded shares add up to the bill.

- **See when your car gains or loses a feature.** Vehicle Capabilities lists the changes and names the routines that use a feature the car no longer offers.

- **A window saved in the car follows new prices.** When tomorrow's prices arrive before the window starts, the new hours are sent once, and a timer you changed is left alone.

- **See how long the battery sits low, mid and high.** The battery health card shows time in each range from observed readings only, with how much of the period was observed.

- **The charge line shows that energy is arriving.** A light runs along the filled part while the
  car charges, and the line lights once when the charge finishes. VoiceOver announces the finish.

- **See charger faults over time.** Home Charging settings list faults by charger and by the phases that carried current just before, and say when the phase is unknown. Only faults seen while Hisingen is running are recorded.

- **Assign charger sessions that match no car.** Home Charging lists them with the cars that charged at the same time. Choose a car or mark the session as a guest’s, and undo it later. A new import keeps your choice.

- **Check that the charger still holds your hours.** For Easee night schedules and NexBlue timers saved from Hisingen, the charger's timer is read back and compared after timezone or clock changes. Differences are only repaired after you confirm, and a timer that cannot be read is marked unverified.

- **Set a monthly charging budget.** History shows recorded cost, estimates and a month-end projection from the planned departures apart, and notifies once when the budget is passed and once when the projection passes it.

- **See what is lost between the wall and the battery.** Matched home sessions are totalled, with estimates kept apart and mismatched counters left out.

- **Charging places have a map.** Charging by Location can show the places as pins with a table per place and currency; a place you keep off the map is left out of both, and privacy mode hides it all.

- **Import public charging receipts.** History previews a CSV of receipts, matches them to sessions by time, energy and currency, asks you to choose between competing matches, and can undo a whole import without deleting the sessions you already had.

- **Track what timed charging saved.** History compares each priced home charger session with a simulated charge of the same energy starting when the cable went in, by month, year and in total, and says how many sessions could be compared.

- **The planner learns your charging speed.** After three home sessions at a charger it plans with the power measured there for each battery range, and falls back to the configured power when there are too few or the latest ones differ a lot.

- **Make an employer charging statement.** History builds a CSV for one month with metered and estimated energy in separate columns, one row per rate that applied to a session, and totals that are the sum of the rows.

- **Charts answer the keyboard.** Focus a History, house energy, price or solar chart to step through readings, jump between peaks and missing intervals or go to a date, and VoiceOver announces each value with its source and any gap before it.

- **Mileage claims can be filed by period.** Rates are dated, submitted rows are frozen, and a second submission for the same month exports only corrections in the original distance unit.

- **The command line prints a versioned snapshot.** `hisingen cli snapshot` returns plans, service health, command outcomes, trips, prices and week and month totals as JSON, with cars named by an opaque reference, explicit nulls and no location.

- **Climate timer settings.** Plan lists the temperature, seats, steering wheel and battery preset that climate timers apply, from the Polestar Developer Portal.

- **Freezing mornings can finish close to departure.** When the forecast at departure is below freezing, the planner picks a window that ends near it and shows the extra cost.

- **History from two Macs can be combined.** **Combine from Another Mac…** under Database Backup
  previews what a backup would add and where the two differ, keeps what was typed, moves trip notes
  to the same drive, and adds nothing when the same file is combined again.

- **Every remote command in the command palette.** ⌘K now offers climate, locks, windows, charging, limits and
  more, finds tabs and commands in your language, says why a command cannot be sent, and sets a limit when you
  type the number.

- **Command timing is split in two.** History shows how long the vehicle service took to answer and how long until a reading showed the effect, with sample counts, median and 95th percentile. Commands the car cannot prove stay out of the confirmation rate.

- **Check every connection at once.** Check Connections in Settings reads from your car accounts, charger, house meter and price source, and offers the one fix that fits each problem.

- **The Log points out unusually high consumption.** When your newest trips, at least five and 100 km, use 15% more than earlier trips in similar temperatures, it says so without guessing at a cause.

- **Battery and range now count to a new reading.** A charge that moves from 80% to 90% passes
  through every number between, and the charge line fills at the same pace. Opening the panel
  counts from the figures it showed last time, so the progress made while it was closed is
  visible. Under Reduce Motion the new number fades in, and VoiceOver reads only the reported one.

- **Dated electricity contracts.** Settings, Electricity can hold your old and new contract with their start days. A preview shows what each home charge would cost, including a charge that runs across midnight into a new contract, and applying it keeps the recorded and typed costs.

- **You can try Hisingen without signing in.** Try with sample data on the sign-in screen shows an invented car; it raises no alerts, is never remembered as one of your cars, and Exit demo removes anything entered there.

- **Plan Results explains a missed departure.** It lists what was seen in time order, such as a stopped charge, a low charge limit, a missed window or old readings, and names possible causes separately.

- **See a diagnostic report before you save it.** Export Diagnostic Logs opens the exact contents, lets you choose the time range, and offers a version with field names only and no values. Nothing is uploaded.

- **Inspection, insurance and vehicle tax have due dates.** Log, Period Report keeps one date per car and kind with a single reminder two weeks ahead; changing, renewing or removing a date replaces that reminder.

- **Backups can be encrypted with a passphrase.** It covers the weekly copies and manual exports, opens on any Mac, and can convert existing weekly copies. Plain backups still restore.

- **Erasing now shows what it reaches first.** The confirmation lists the affected cars, stored history and recovery copies, and which backups and exported files are kept.

- **evcc status.** Settings can show the first charging point of an evcc on your local network. It is read only and off until you enter an address.

- **Exceptions are one menu away.** Right-click the menu bar icon to see only new and cleared warnings, stalled charging plans and stale readings across your cars, with an all clear or unknown state and a way straight to each car.

- **Compare two fast charges.** A fast charge can be overlaid on the previous fast charge, with average power in each shared 10% band, both peaks and both outside temperatures.

- **Group sends now show each car's result.** The last group send lists every car as waiting, acknowledged, observed, not confirmed or unknown, even after you switch cars. An unknown send is never repeated.

- **Göteborg Energi grid tariffs.** Presets for houses and apartments carry the 2026 and 2027 price lists, with the house tariff's three-peak power fee.

- **Hiding a card now says what relies on its data.** When no other card shows a reading, Hisingen names the reports and rules that use it and lets you keep reading it or stop.

- **You can ask your history a question.** Ask your history under History turns a question such as "how far did I drive last month" into a figure and a period, computes it on this Mac and lists the records behind it; the two pickers work without a question.

- **A removal in history can be undone.** After deleting a logged trip, a fill-up, a maintenance
  entry, a named place or an import, **Undo** puts it back once, with the notes and
  classifications it had. Erasing history or locations cannot be undone.

- **Hisingen can find Home Assistant on your network.** Press Find next to the address instead of
  typing it. macOS asks for local network access the first time.

- **Check and repair the Home Assistant charger mapping.** Home Charging settings now check each mapped entity's unit, value and age, report what the token is allowed to see, and suggest the new id of a renamed entity, all without operating a switch.

- **Plan from a price sensor or fixed time bands in Home Assistant.** Plans no longer need Tibber: the component (1.2) reads timestamped prices or your own daily bands, handles negative prices and both clock changes, marks missing intervals as estimates and refuses a different currency.

- **See what solar charging in Home Assistant is doing.** The charger card and settings show who controls the charger, the meter reading's age, the last requested current and how to lift a retained limit, with a warning when the report is old. Hisingen only reads it.

- **Read an inverter and home battery through Home Assistant.** Measured generation, grid export and battery discharge each come from their own power sensor and are shown in kW with the time of the reading. Old readings are marked, and nothing is written.

- **House Energy is now a card you can add to any tab.** It shows live house power from your meter and Tibber's energy use, prices and cost. Settings, Electricity still holds the connections.

- **Fuel and electricity side by side for plug-in hybrids.** History adds both over the same whole months with the distance driven, and lists months without a fill-up as unknown fuel use instead of zero.

- **A Journey Log import is reviewed before it is stored.** Each row is set against the inferred
  trips and the trips already there, rows can be left out, a file whose dates read both ways asks
  for the order, and **Imported Files…** removes the trips of one import.

- **Last parked position.** With location history on, Car keeps showing the last recorded position when the car reports none.

- **A warning before the last start that meets Ready By.** It uses the power measured in recent home charging, repeats only when the time or target changes materially, and never changes a limit.

- **Departure times can be suggested from your trips.** Each weekday shows the morning departures behind its time, and nothing changes until you accept it.

- **You can track a lease allowance.** Enter the contract dates, allowance and excess rate to see distance used, the projection with its reading date and the expected excess cost, also after an extension.

- **See why live updates are not running.** Service Refresh names the cause, such as a sleeping car or repeated drops, and shows the next attempt and the next timed update.

- **A period is compared with the one before it.** Log opens with the change in distance and energy when the log covers
  both and there is enough to compare, and names what stands out: a thirsty drive, slow charges, loss while parked or a tyre losing air.

- **Budget, lease and charging plans in one card.** Reports shows where you stand against your monthly charging budget,
  your lease and a public charging plan, and where the pace leads.

- **Places and routes.** Trends lists the drives you have made three times or more, with their usual distance, journey
  time, energy and temperatures, and a map shows where the car stopped. The map loads only when you ask for it.

- **Log opens on a day timeline.** Drives, charges, warnings, commands and changes stand together under each day, with
  the day's totals. Trends and Reports are pages of their own, and Log remembers the page and period you left it on.

- **Trip rules.** Classify trips by day, hour or named place, and classify the remaining ones together. A trip you
  cleared yourself is left alone.

- **Log uses a wide dashboard window.** Open the dashboard window with ⌃⌥D and drag it wider: Timeline puts the day list
  beside the period's summary, and Trends and Reports stand in two columns. The other tabs stay centred at their own width.

- **Year in review.** A square for each day of the year shows how far you drove, with the longest trip, busiest day and
  coldest drive. Click a day to open it in the timeline, or save the year as a PDF.

- **Add taxes and fees to ENTSO-E prices.** Enter markup, energy tax, grid fee and VAT per zone under Settings, Electricity, and the European planner card shows each part and uses the all-in price, without adding VAT again to a grid fee that includes it.

- **The menu bar text can be built from your own list.** Choose the readings and their order,
  separately for a parked and a charging car, with a preview of each state.

- **The mileage log is checked before export.** It flags business trips without a reason,
  overlapping trips and odometer breaks, opens the trip concerned, and lets a finding be accepted
  as it is. Exporting with findings left open asks first.

- **More European price zones.** Day-ahead prices cover 15 more bidding zones, from Estonia and Poland to Spain and Portugal, with your own ENTSO-E token.

- **Add more grid rates by season and day.** A custom grid tariff can hold further rates for chosen months, hours and weekdays or weekends, and the first one that matches wins over the high-load window.

- **Arrival and departure rules can watch a named place.** A position drifting at the edge does not fire the rule again, and removing the place turns the rule off.

- **Places can be named.** Name a trip's start or end from its menu; every trip and the mileage
  log inside that radius then read the name. **Named Places…** renames, resizes and removes them,
  and removing one turns off the location rules that watch it.

- **The charge limit can follow below-zero prices.** Choose a ceiling and Hisingen raises the limit while the total price with your network fee is negative, then puts it back.

- **Octopus Agile prices.** Half-hour prices for the 14 Great Britain regions can drive the charging planner. No account or key is needed, and nothing is requested until you turn it on.

- **Official mileage rates.** The mileage log can fill its rate from a dated tax-free rate for Sweden, Norway, Denmark, Finland or the United Kingdom, matched to the month you export. Your own rate stays until you choose one.

- **Owners can report what works without identifying the car.** Copy owner report in the capability matrix copies model, year, connection and capabilities with no VIN, plate, name or position, and the vehicle guide lists owner reports separately from verified support.

- **The parking card shows a map.** It marks the last reported position with its age; privacy mode hides the map and address and keeps the age in words.

- **Compare with a petrol car you describe.** Enter its consumption and fuel price in History to see what the same recorded distance would have cost, marked as hypothetical and kept out of every cost total.

- **The planned window can be kept by the car.** Save window in the car writes it to the car's charging timer, confirms it from the car's next reading, and puts your previous timer back afterwards unless you changed it. Split plans are not offered.

- **Charging plans keep their results.** Plan Results shows the target, the charge level the car reported and what happened in each window. Windows missed while the Mac slept are explained and never run later.

- **The planner can be tested on your own history.** Back-test the planner compares the last 90 days of charging with the cheapest window known at the time, counts sessions without enough data and sends nothing to the car.

- **Choose which tools the Charging Planner card shows.** Under Settings, Tabs and Cards, **Show in card** turns trip planning, winter storage, price outlook and the other rows on or off. An active trip or storage limit stays visible.

- **The Charging Planner can control the charger instead of the car.** Choose a charger paired with one car, including for a car Hisingen can only read. Commands go to one device, and an unconfirmed start is never repeated on the other.

- **Pollen at the car.** The weather popover adds pollen in season and the hour the outdoor air values are for.

- **Vehicle to load.** Log lists the stretches in which power was taken from the battery, apart from charging and parked drain.

- **The planner counts power-peak fees.** A custom grid tariff can name a monthly fee per kW, and a cheap hour loses when the fee it would add makes it dearer in total.

- **An outlook past the published prices.** The planner estimates the next day from the same hours of earlier days, labels it as an estimate and shows how far such estimates have been off.

- **Phone alerts can be generic for each destination.** A preview shows the lock screen message, and a private destination receives no car name, place or identifier. Private notification details now covers phone alerts completely.

- **Keep public charging prices by network and date.** A dated price plan for a named network applies to public sessions whose location name contains it, after the same preview as home contracts, and costs you typed or imported from a receipt stay as they are.

- **Data Portal calls are now explained.** Settings → Accounts splits today's Polestar Developer Portal calls by car and cause and previews how many scheduled reads another cadence would displace within the daily allowance. The preview does not change the cadence.

- **The parking map can show a range circle.** It draws the car's range estimate as a straight-line radius with a reserve you choose kept back, and says that roads are longer than that.

- **See how far range estimates were off.** Saved departure estimates are compared with trips that started nearby, grouped by temperature and distance, with coverage shown and groups under three trips hidden.

- **Reports can save themselves.** Choose a folder under Recurring Report and each finished week or month is saved as a PDF; if the folder cannot be reached you are told once and the missed reports are written when it returns.

- **Check the charge a round trip needs.** Enter the distances and reserve, or fill them from a calendar event that states one distance, and save the departure as a trip. The route and elevation are not included.

- **Routines check every step before the first one is sent.** If a later step cannot run, nothing is sent. A step can also wait until the car confirms the one before it.

- **See what happened to each step of a routine.** Steps show as confirmed, sent, uncertain, not sent or skipped, and you can run the ones that never reached the car.

- **Send the Charging Planner's times to Home Assistant.** Home Assistant runs the same split windows, deadline and minimum while the Mac sleeps, and the Mac sends no start or stop of its own for that car. It needs Hisingen component 1.3.

- **See when each vehicle service last answered.** Service Refresh marks values kept from an earlier refresh and lists what the last refresh changed.

- **Prepare a service visit sheet.** Pick warnings and maintenance entries, preview every line and save a PDF without location or VIN.

- **Keep receipt files with a charging session.** Attach a PDF or image up to 10 MB, view it in the app and remove it again. The copy is part of the local history and full database backups, and is erased with it.

- **A settings page can be opened directly.** Use ⌘K in the panel, the new Shortcuts action, or a
  link such as `hisingen://settings/notifications`. A Focus can also apply one of your saved
  layouts, and your own arrangement comes back when it ends.

- **Settings opens on an overview.** It lists what needs your attention, what you changed since
  Hisingen started, and the state of your alerts, automations, electricity rate, theme, backup and
  connected services.

- **Settings can be shared between Macs.** Pick the same iCloud Drive folder on each and Settings
  shows when another Mac has different ones and what they would change. Themes and saved layouts can also be exported and
  imported as files.

- **Settings changes can be undone.** Undo the latest change from any page or pick an older one
  under Recent Changes. Each page also lists the settings that differ from the default, with a
  reset for each.

- **Shortcuts and Siri list your cars.** Car actions have a Car field, cars that share a nickname are told apart by the end of their VIN, and saved shortcuts that type a name keep working.

- **Simple mode for the panel.** A short set of cards with every warning, chosen under tabs and cards. Your own layout returns unchanged in Full mode.

- **Siri shows the battery, status and charging answers as a card.** The spoken answer says the same figures and how old the reading is, and Privacy Mode leaves the car's name out.

- **A slow tyre leak now comes with a time estimate.** When the rate is steady, Hisingen says about how many days until that tyre is 20% below the others; an erratic trend gets no estimate.

- **Rehearse an overnight solar charging failure.** See what a silent meter, a Home Assistant restart or an unavailable charger would do and whether a lowered limit might stay on the charger. Nothing is sent to it.

- **Compare solar and a home battery for the next day.** Grid only, solar, storage and both are shown with import, cost and load covered. It is read only.

- **Trips and charges can be found in Spotlight.** Turn it on under Privacy to search their dates and figures, without places or notes. A result opens Log on that day; private trips stay out unless you include them, and deleted or hidden records leave the index.

- **The household cap can come before Ready By.** With the cap first, the planner charges only inside it, also below the minimum charge, and shows the shortfall and the earliest finish. Ready By still comes first by default.

- **See whether a charging subscription pays off.** A network plan can carry a monthly fee and the price without it, and the dated contracts sheet compares what you paid, fees included, with the same sessions at the standard price over complete months.

- **Import new grid rates without an app update.** A tariff file applies from its start date, earlier days keep the rates they had, and a file that is unreadable, for another country or out of range changes nothing.

- **Compare two electricity contracts on your own charging.** History replays recent months of home charging under fixed, hourly or 15-minute prices with their monthly fees, and leaves a day out of both when either cannot price it.

- **Tibber can supply the grid fee and energy tax.** Add your own Tibber Data API client in Settings, Electricity, and planning and session costs use Tibber's figure instead of the grid tariff.

- **Two fingers on a trackpad now change tab and pull to refresh.** Both gestures only answered a
  held mouse button before. The page moves with the hand, keeps its speed when released, and
  resists at the first and last tab. The swipe follows the "Swipe between pages" setting in macOS.

- **A trip can replace Ready By once.** Give a departure and, if the car takes one, a higher charge limit; your usual limit returns afterwards unless you changed it.

- **Trips can show their energy.** It comes from the car's energy counter around the trip or from an imported Journey Log. Trips with a reset counter, a charge in between or no close reading say so instead.

- **Trips can carry tolls, congestion charges and parking.** Each is entered once per trip in the currency paid, and period reports total them per currency.

- **Trips have a map.** It flags the two ends and dots only the positions that were recorded on the way, without drawing a route; the old Route button is now Directions, since it asks Apple Maps for a suggestion.

- **Inferred trips can be split and joined.** **Split or Join…** on a trip cuts it at one of its
  recorded readings or joins it with the trip before or after it, showing any stretch with no
  trip recorded. Notes and classifications follow, the correction holds when trips are inferred
  again, and it can be undone.

- **Hisingen can suggest business trips.** Opt in under Log → Reports → Ownership records. Routes you have marked as business twice are listed with matching trips, you can exclude places, and nothing is classified until you accept it. Trip rules run first, and what a rule classified does not count as your own choice.

- **Try two cars on one supply.** A simulation shows when each car would be done or how much it would be short, on separate plugs or with one cable you move. Nothing is sent to a car or charger.

- **You can compare tyre sets.** Each set keeps its fittings, rotations, tread readings, storage place and rotation interval, and counts only the distance and trips driven while it was on the car.

- **You can save groups of cars.** Settings → Automations reviews which cars in a group can take a command, names why others are left out, and sends only to the cars you reviewed. A car added to the group afterwards is not included.

- **Warranty limits have deadlines.** Record time and distance limits by component. The earlier projected limit is shown, and your own notes are kept apart from terms you checked against the contract.

- **Ready By can differ by weekday.** Each weekday can keep the daily time, use another or have no departure. An overnight window follows the day you leave, and existing daily times stay as they are.

- **Windows can set the currency on old charging sessions that only say "kr".** Under Settings, Local data, preview them by month, choose SEK, NOK, DKK or ISK, and undo the latest change. Amounts are not converted, and sessions without any currency stay unchanged.

- **Winter storage keeps a lower charge limit.** It pauses your minimum charge and puts your usual limit back when you end it, unless you changed the limit yourself.

- **A year in review you can share.** **Export…** on the year card previews one year's distance, trips, charging and costs as text, names the months with no records, and leaves out car names, places and trip labels before you copy or save it.

### Changed

- **A condition alerts once until it recovers.** Repeats for the same car are combined into an open incident, listed under Notifications, and a fresh recurrence alerts again. Other cars are not affected.

- **The app icon is redrawn.** One roofline over an amber charge line, with real transparent corners,
  separate drawings for the smallest sizes, and dark, clear and tinted styles on macOS versions that
  have them. The Windows icon follows.

- **Charge Now status.** Where the service cannot read the override back, the charging card now says what the car has reported about charging since you pressed, or that it is unknown.

- **Charging controls show where schedules run.** Auto-Start explains when the Mac must stay awake and why charging may continue. Car and NexBlue timer editors identify which device runs the timer.

- **Times in Settings can be typed.** Enter 7, 730 or 07:30, step a quarter of an hour with the
  arrow keys or pick a whole hour from the menu. The time counts as you type it, and the digits
  now follow the text size.

- **Accounts is now Connections.** Vehicle accounts, chargers, Tibber and the house meter are signed in on one page, with a status list that puts broken connections first.

- **The planner skips the chart when the price never changes.** With one price all day it says charging can start
  now, not that now is cheapest.

- **Hisingen has its own icons.** Tabs, cards, controls, Settings, the command palette and the
  widget share one drawn family: the line is the car or the object, and the solid part is what the
  icon is about. Each door, window and lid has its own icon, and one action now looks the same
  everywhere it appears.

- **Log charts show the change.** Consumption, tyre and cabin charts no longer start at zero, software updates and tyre
  work are marked on the consumption chart, and two readings are shown as figures. Keep the charts you use most on top of
  Trends.

- **Command history reads as words.** Commands use their names, the same command repeated in a day is one row with a
  count, and a failure shows its reason under it.

- **One export sheet for the Log.** Choose what, the format and the time in one place. Trips, charging sessions, the
  period summary and a home charging statement for an expense claim can be saved as a PDF.

- **Import trips from more logbook apps.** A CSV with departure and arrival, origin and destination or a classification
  column is read like one from Journey Log.

- **More to do with a charging session.** The curve opens under the session you click, with steps to the older and newer
  one and a comparison with similar charges. A session your home charger did not measure can be deleted, with undo.

- **The menu bar icon shows the charge level and says its state by shape.** The line under the car
  fills with the battery, or with the tank on a car without one. Charging, plugged in, climate,
  full, warning and offline each have their own silhouette, so they can be told apart without colour.

- **Pair as many chargers as you have.** One holds the live connection and the others are read every five minutes, one after another, and their saved mappings carry over unchanged.

- **Motion across the panel is quicker and more consistent.** Tabs move the way the row was
  travelled, the refresh arrow turns until the refresh has finished, limits and temperature keep
  up with repeated clicks, reorderable cards show their handle on hover, and the floating charging
  panel resizes smoothly.

- **Cleaner layout on every tab.** Cards share one left edge and keep the same right edge while you scroll, tab
  headings stand out from card headings, and an empty Plan tab says whether controls are switched off or
  their cards are hidden.

- **One name for each thing.** Charge target is now charge limit and cabin cleaning is now air cleaning, in the
  panel, Shortcuts and exports. Climate faults and unconfirmed timers read as words, not codes.
  German, Dutch, Portuguese and Chinese address you the same way throughout, and every command that sets the car's current
  is called current limit.

- **Parked loss says how much it saw.** The Log now shows the observed parked hours, how much of that time has a temperature reading, and a weekly trend.

- **Moving the planner to another device waits until it is safe.** The new device is read back first, a running window ends where it started, and you decide if it takes too long. After sleeping past a window end, no new start goes out until the car reports that it stopped or you confirm it.

- **Polestar charging checks now cover both timer states.** The hardware checklist separates command acceptance from measured charger power.

- **Refused commands.** A command the car refuses for its privacy setting, its mode, another running command or a car error now says what to do.

- **Rules need permission to change charging values through a routine.** A routine started by a rule or a schedule no longer changes the charge limit or charging current unless Allow Rules to Change Charging Values is on. If you have such a routine, choose that in the action menu of any rule under Automation.

- **Settings is rebuilt on one layout.** Every page has its name at the top, labels on the left
  and controls on one right edge, in the panel's own type. The sidebar keeps its place in a narrow
  window for longer, works with the arrow keys and shows a count where something needs you.

- **A settings export now holds far more of your settings.** Your themes and saved layouts come
  along. Importing shows what would change, lets you leave pages out, and can be undone afterwards.
  A file from an older version leaves settings it does not mention as they are, and one made during
  a Focus holds your own layout instead of the one the Focus chose.
  Imported automations are added to yours, switched off, and remote controls stay off until you
  turn them on.

- **Each car has its own page in Settings.** Nickname, theme, muting and reference figures are
  together under Vehicles, and switching car no longer closes the window.

- **Settings uses plainer words.** For example, Vacuum & Checkpoint is now Compact history file,
  and Vehicle Capability Matrix is now What Your Car Supports.

- **Compare charging times lists missing prices and the capped plan.** Immediate and cheapest windows are shown with cost and finish time, beside the cheapest window your household cap allows.

- **The app takes up less space.** The build removes a symbol table that only a debugger uses,
  which was more than half of the main program file. Each release keeps its debug symbols as a
  build artifact for 90 days, so crash reports can still be read.

- **Power-peak fee changes now have a start date.** Settings keeps the earlier rule for the days before it, lists what applied until when, and removing the fee no longer changes how earlier months are read.

- **Hisingen names the reason when a Volvo service returns nothing.** Provider Access separates a missing permission, a market limit, an outage and a missing answer. Volvo’s “not found” is no longer reported as a market limit. ([#147](https://github.com/NicolasKheirallah/Hisingen/issues/147))

- **Windows dataset exports no longer load the whole history into memory.** Settings reads the selected dataset in pages from one snapshot and writes straight to the chosen file, so rows recorded during the export are left out, and you can cancel without leaving a partial file.

### Fixed

- **The app builds with Xcode 27.2 again.** Swift 6.4.2 aborted while compiling the Log dashboard's opaque column view inside its animated content; the column is now a named view.

- **Changing the vehicle angle could slide the old picture the wrong way.** The outgoing picture
  used the direction of the previous change, so turning back moved both pictures to the same side.

- **Undo and Reset could leave an automation's action behind.** Rule actions such as Notify me
  or a Shortcut were stored outside the settings catalog, so undoing a rule action or resetting
  Automations did not remove it. Removing a rule now drops its action in the same change, and
  undo restores both.

- **Several icons drew nothing.** Some rows, among them the warranty badge and the large panel size,
  named icons that do not exist and showed an empty space instead. A test now checks every icon name
  in the sources.

- **The floating charging panel could disappear when a charge restarted.** A new charge that began
  while the panel was fading out was hidden by the end of that fade. The animated menu bar icon
  could likewise stay still after the display woke.

- **Combining another Mac's history now matches charging sessions on macOS 26.** SQLite 3.50
  rejected the session map's outer table alias inside its ordered
  subquery, so Combine failed with `no such column: o.id`. A window function now
  ranks the matching sessions inside the join.

- **A command always gets an answer where you sent it.** The result now stays under the tab bar on every tab
  without moving you from the control, VoiceOver reads it aloud, and a result you close stays closed. Limit
  sliders keep your choice while the command is on its way and let go of it if the car refuses. The
  answer from a home charger is read aloud too.

- **The log now names the reply behind an unknown command outcome.** When a Polestar command reply
  carries a status Hisingen does not recognise, or none at all, the error records which.

- **A Focus no longer changes your mutes for good.** When it ends, a car it muted gets its alerts
  back, and a car you muted yourself stays muted.

- **One car that failed to refresh in the background held back the others.** The background scan
  stopped at the first car that returned an error, so the cars listed after it on the same account
  kept old readings. It now goes on to the next car, and still stops when the sign-in, the
  connection or a request limit is the cause.

- **Trips show their energy and cost.** Hisingen estimates a recorded trip's consumption from the battery and marks it as
  an estimate. The consumption trend now plots use from one charge to the next instead of the car's long-term average.

- **Log figures agree with each other.** The period report and monthly mileage use the same trips as the list, so hidden
  trips stay out and logged or imported ones are counted. Distance driven while nothing was recorded no longer counts as
  driving time, sessions without a peak reading no longer pull the average peak down, and a long period says which dates
  its lists cover.

- **Log search opens what it finds.** Trips, commands and changes open like charging sessions do, trips can be found by
  place, purpose or note, and a search without a match no longer hides the search field.

- **A trip costs the same wherever you read it.** Trips are priced at what charging cost that month, in the list and in
  the period report, instead of following the selected period in one and the fixed rate in the other.

- **Redaction covers the whole panel.** With privacy redaction on, the number plate, VIN and saved places
  no longer appear in the Car header, the car menu, tooltips or the names of exported files.

- **Car shortcuts match the menu.** The numbers in the car menu are the cars ⌃⌥1 to ⌃⌥9 open, and Escape
  closes the window you are in, not the panel behind it.

- **The panel no longer shows values nobody reported.** Starting climate stopped inventing 30 minutes left,
  a charger or saved location with no reported limit says so, and climate time left counts down from the
  moment the car reported it.

- **Climate can be started from Plan on cars with no climate settings.** The card there described climate but
  offered only air cleaning. Its heading also lines up with the others while climate is off.

- **Plan shows a charging window that is already open.** A window that started last night, at a saved location
  too, is drawn on the day line until it ends, with the end time in words.

- **Counts and numbers follow your language.** One trip is no longer "1 trips", percent signs are spaced as
  each language writes them, and currency signs such as € stand where the language puts them.

- **Command banners, receipts and settings rows still slid under Reduce Motion.** They now fade.
  Resizing the panel follows the setting too, and live indicators stop when the app is in the
  background.

- **Setting a scheduled action no longer runs it at once.** One that was switched on or moved to a
  time within the last quarter of an hour sent its command immediately. It now waits for its next
  time.

- **A new automation no longer starts before you have finished it.** New rules are switched off
  until you turn them on, and sending an action to every car asks first.

- **Hisingen no longer guesses your European price zone.** Pick it once before spot prices are
  used. Grid tariff amounts now carry their units, and the WLTP range follows your distance unit.

- **Settings search works in every language.** It finds rows by the words on screen and by common
  words for them in each of the app's languages, and shows results under their page.

- **The drag type for tabs is now declared in the app bundle.** macOS logged a fault because
  `io.kheirallah.hisingen.tab`, used to reorder tabs, was missing from `Info.plist`.

- **Choosing a theme changes the app again.** A theme saved for one vehicle no longer overrides the one picked under Appearance, and single-series history graphs now use the theme colour instead of orange.

- **Timer presets.** A battery preconditioning timer setting is no longer read as the battery's current conditioning status, and queued timer and charging changes stay visible after a refresh.

- **A damaged schedule, trigger, routine or shortcut setting was lost for good.** Hisingen reads a
  setting it cannot decode as empty, and the next change overwrote it. The original data is now
  kept beside the setting so it can be recovered, is left out of exported settings, and is removed
  when you reset all settings.

### Security

- **Plug & Charge.** Car shows support and certificate presence separately, and the certificate ID is no longer stored.

## [3.1.3] - 2026-12-22

### Added

- **Plan now previews and saves a NexBlue one-time charger timer.** The charger-timer section offers an explicit editor with start and end times, repeat days and an enabled state, previews the exact timer before saving, writes it through the provider's own timer contract, and reloads the list from the charger afterwards instead of assuming the write landed.

- **Polestar connection mode can be switched in Settings.** Polestar accounts expose an interactive/Data Portal/augmented mode picker, portal credentials remain in protected storage, and the Data Portal budget remains visible.

- **Settings search and availability rules are covered.** The settings catalog keeps destinations searchable, including permission pages that can re-enable a feature.

- **Windows account settings now show health and offer real account actions.** Each connected
  account reports whether it is signed in, read-only or unavailable; Re-sign in, credential storage,
  a connection test and per-vehicle or whole-account sign-out are wired to the host. Provider client
  credentials are stored with Windows DPAPI and apply at the next launch.

- **Run deterministic App-level tests for Car projection, Car command availability and Settings navigation.** The new WinUI test project is part of the solution and the Windows CI selection, so page wiring and search destinations can fail a build instead of relying on a manual check alone.

- **Windows automation now sees live position, calendar events and prices.** Geofence rules use the
  car's reported position, calendar preconditioning reads upcoming appointments, and price threshold
  rules compare the planner's settled series against the reader's rate policy and chosen basis.

- **Car capability inspection now shows account linking, equipment serials and backend control limits.** The values come from GetMyCars beside the existing command flags; a raw row is labelled as raw instead of being presented as a decoded reading.

- **Windows Car shows doors, openings and ambient conditions as their own sections.** Each reported
  panel gets a row and a side-profile highlight, the central lock state appears on the doors, the
  all-clear summary names whether everything is closed and locked, and the decoded vehicle outside
  temperature has an ambient-conditions card.

- **Car reading freshness shows relative and clock time, source word, ingest lag and event ids.** Old readings carry the warning state, and an absent timestamp stays absent.

- **The handover folder carries charging source and wallbox details, a maintenance CSV and equipment serials.** It still writes every stored session and trip without a row cap and accepts localized labels.

- **Windows Car now has an interior hero view even when no interior picture is available.** A
  downloaded provider image is used when one exists; otherwise the page draws its own interior
  placeholder, with no button or pointer action attached. Choosing a view resets to the exterior
  when the supplied interior image disappears.

- **Windows Car parking now shows the motion and position detail the reading carries.** The card
  keeps the coordinates and the speed row while the car is moving, and adds altitude, GPS accuracy
  and the vehicle heading when the provider reports them. Missing fields stay out instead of
  appearing as zero. With vehicle-location sharing enabled, it also resolves one parking address
  through OpenStreetMap and keeps the answer for the day.

- **Windows Car now reads the records it already stores instead of leaving them blank.** The page
  supplies the in-service warranty date, a battery-health estimate and stored health milestones,
  service odometer samples for its forecast, the latest recorded charging or trip activity, the
  provider's own advertised capability flags, and the provider access scope.

- **Windows Car now reads the release notes Polestar publishes with a software update.** The long
  description is shown in the software card, with the short summary as a fallback when the service
  only carries that. A build with no description still says the notes are unavailable.

- **Windows can export the Car report and handover pack as files.** The report can be shared or
  saved as a PDF, the factory passport can be saved as CSV, and the handover pack writes a folder
  with a summary, charging and trip CSVs, the passport and the plain report. Identifiers stay out
  when privacy redaction is on.

- **The Car report now leads with the macOS summary.** It names the data source and age, architecture,
  battery, range, charging target, service and warranty, calculated state of health and parking,
  followed by the estimate disclaimer; redaction still removes identifiers and location.

- **Car rows now distinguish warnings, information and raw backend fields.** Service due, failed
  updates, degradation, poor air quality, expired cover and cold-battery rows carry their own state
  instead of looking like ordinary readings.

- **Windows charging history keeps where a session happened and what it cost.** Completed sessions
  store the place, charger-metered energy and cost, spot and stored cost, tariff price and currency,
  and a session editor can merge corrections without erasing a measured total.

- **Add `routines`, `chargers`, `vehicles` and `export sessions` to the command line.** Covered by the focused regression tests and review.

- **Add the seven remote commands to the command palette.** Each row is disabled with the shared authority's reason when consent, capability, grant or cooldown blocks it; running it goes through the same command path as Now and Plan.

- **Mount live cards in reader-built tabs and honor the Plan tab's composition, order and portable cards.** Composed tabs now render the same Now/Plan/charger/receipt cards instead of placeholders, and default Plan no longer leaks Access, OTA, openings, tyres or location cards.

- **Handle the full set of Hisingen deep links on Windows.** Car selection, refresh, settings, status, climate, locks, windows, tailgate, charging limits, timers, OTA and charge locations parse into the same typed command path; malformed or unregistered links fail without sending anything.

- **Crashes and slow projections now leave evidence.** Unhandled exceptions write a bounded thread-info minidump (no heap memory, so no credential sweep) under the log folder, startup diagnostics formatting can never throw into its caller, and deferred-projection and Log recompute durations over threshold are logged with coalesced counts.

- **Windows distribution strategy is now defined as standalone x64 by default plus signed MSIX.** The release
  runbook records the conditional MSIX path and every entry that is neither signed nor tested in this branch.

- **Windows can read Easee, Zaptec and NexBlue chargers directly.** Each vendor client signs in,
  lists chargers, reads live telemetry and finished sessions, and sends only the commands the vendor
  actually defines; an unavailable cloud or a refused command is reported as it is.

- **Windows can read European day-ahead prices from ENTSO-E.** The A44 client validates the token,
  keeps only the requested bidding zone's MWh series, refuses unreadable or conflicting periods and
  exposes the slots the automatic price path needs outside Sweden.

- **Windows now has a solar forecast and a live grid-carbon reading.** Open-Meteo radiation follows
  the saved array angles and the car's last position, Electricity Maps supplies the current intensity
  for the active Swedish or European zone, and both keep a last good answer briefly instead of
  blanking on one failed refresh.

- **Windows can hand a charging plan to the Home Assistant component.** Preview, submit, cancel,
  pause, resume and status calls use `hisingen_home_charging`, a stored plan record defers the
  vehicle-side scheduler, and an accepted call without a readable plan status is reported as a
  failure instead of a success.

- **Windows now persists the Swedish spot, ENTSO-E day-ahead and Tibber price series across restarts.** The cache is keyed by zone or home and a token fingerprint, is cleared when the token or zone changes, and backfills the planner without ever treating an old slot as the current price.

- **Windows imports finished direct-charger sessions.** An Easee, Zaptec or NexBlue session is
  normalized with its measured provenance, overlapping reports from the same charger collapse to one
  delivery, and re-running the import is safe.

- **Windows can plan automatic charging outside Sweden with ENTSO-E day-ahead prices.** Settings
  stores a verified token and bidding zone, the planner uses the European series and its currency,
  and a missing token or zone is refused instead of falling back to a Swedish price series.

- **Windows Settings now offers the Ellevio, Radius, German and Liander grid presets.** The
  grid-tariff form also stores a monthly capacity fee, its peak-day count and night weighting,
  keeps them across a relaunch, and shows the capacity charge on its own line beside the per-kWh fee.

- **History restores the last reading after a restart and imports the full macOS history.** A
  rank-capped snapshot row keeps the most recent answered reading as a stale fallback, and a
  macOS backup now brings battery health, air quality, tyre pressure, warnings, connectivity,
  cabin climate, fuel fill-ups and maintenance across as well as the existing sessions and
  samples. The imported rows keep their own timestamps and never repeat the VIN in the payload.

- **Idle and overstay fees are calculated from the saved rules.** The session detail resolves
  the reader's charger or location rule against the stored cable-out time, applies the grace
  period and started-minute rounding, and shows the fee as its own line instead of folding it
  into the energy cost.

- **History now records the warning, tyre, battery, cabin and air-quality families it already reads.** A
  schema-v4 upgrade adds a scope-and-time index without touching existing rows, and a fresh
  snapshot writes the missing families through the same erase barrier as the rest of the ledger.

- **Windows reads a direct Easee, Zaptec or NexBlue charger once its account is stored.** The
  vendor client is built from protected credentials, its charger joins the same card and command
  path Home Assistant uses, and a missing account leaves the charger path closed.

- **Windows now opens the Home Charger plan editor.** Edit plan is reachable from the charger card
  on Now and Plan, previews and submits against `hisingen_home_charging`, and offers pause, resume,
  cancel and status refresh. The card shows the component's phase, target and deadline.

- **Windows shows the live solar forecast and grid carbon beside the home charger.** The rows stay
  hidden until the forecast or Electricity Maps reading exists, and the charger's configurable
  network fee now feeds the plan and price figures.

- **Windows can back up and restore its local databases and import a macOS history backup.** A
  backup is a ZIP of consistent SQLite snapshots with a manifest; restore validates every snapshot
  and keeps a pre-restore copy of each file. The macOS import reads only sessions, telemetry and
  charging samples.

- **Inspect, maintain and export local data per dataset.** Settings shows real SQLite page and row statistics, adds vacuum and WAL checkpoint actions, exports trips, sessions, telemetry, health and other stored kinds as CSV or JSON, and includes the notification-claims store in backup and restore.

- **Windows Log records a live charging session and lets the reader correct it.** An in-flight
  session appears with an Active badge before completion, and the editor now saves a note, overstay
  fee, place, charger meter and price; a hand-entered session is filed as a normal history row.

- **Air-quality history now plots AQI, PM2.5 and PM10 from structured readings.** A second chart keeps PM2.5 and PM10 together on their shared scale, the AQI chart marks the moderate threshold, filter life is estimated only from a measured decline, and the summary shows the latest AQI, particulates and HEPA filter percentage without parsing display text.

- **The command audit now reports success rate, most-used command, per-command totals, failures and latency.** Completed, confirmed and acknowledged receipts count as successes, an empty ledger has no invented rate, and the CSV/JSON data set carries the same summary rows as the Log card.

- **The Log now shows the whole remote-command ledger, not just the banners.** Every receipt for
  the selected car is read newest first, including accepted, delivered, completed, confirmed and
  expired outcomes, with the latency and an uncertain-outcome note when the provider never
  settled. The rows are read-only and stay inside the car's history scope.

- **The Period Report can use the reader's ownership assumption for depreciation.** Purchase
  price, purchase date and annual value decline are entered on the report, stored per car through
  the shared ownership preference, and shown in the preview and exports only when every input is
  present; an empty field stays unknown.

- **Log exports XLSX and PDF documents and can start a full local backup.** The selected data
  set and period feed the shared XLSX and paginated PDF writers, and Full backup runs the existing
  whole-store LocalDataBackup action instead of duplicating database code.

- **Tab-separated Log exports are reachable from the format picker.** The option uses the
  existing `HistoryExportFormat.TabSeparated` writer and `.tsv` extension.

- **Fuel fill-ups and maintenance entries can be added, edited and deleted from the Log.** Both dialogs use the same validation as the store, keep missing numbers unknown instead of zero, convert volume and price through the reader's fuel units, and refresh the period report, fuel economy and observations after a save. The stored station and note fields now round-trip, and the fuel export includes the reader-entered details.

- **Windows Log shows stored fuel, warning, activity, maintenance and health families.** The page
  reads the durable history kinds already in the local database, reports recording coverage and
  confidence, and hides observation cards that have no rows instead of showing a permanent absence.

- **The Log overview now explains the period with compact insight cards.** Charging summaries add sessions per week, p90 and average peak power, the dominant charging time, home/public energy and cost, spot savings and the current-month cue; a month/year comparison uses equal elapsed slices and a month-end projection; driving cards report weekday and weekend distance, busiest hour, longest trip, best day and the temperature effect; lifetime cards show parked drain, cost per kilometre and per 100 km, seasonal and normalised consumption, energy split, recording coverage, software markers, warranty and service projections, and home charging's share; a BEV-only emissions card compares the stored grid-carbon intensity with a petrol car.

- **Log charts now cover tyre pressure, air quality, cabin temperature and fuel history.** The
  new cards read the observation rows already stored for the selected period, respect card
  composition, and show an explicit empty state with accessible names when a family has no rows.

- **Windows Log adds a period report card and multi-dataset exports.** Weekly or monthly reports
  step through stored periods with maintenance and odometer bounds, copying and sharing use the
  selected report, and exports cover sessions, session samples, health, telemetry, fuel and
  observations as CSV, JSON, text or tab-separated files.

- **Selected charging sessions now carry a filtered, chart-ready curve and richer detail.** Impossible state-of-charge and power readings are dropped, long sessions are downsampled without losing their endpoints, the 10–80 % time and idle tail are reported, the charging type, anomaly, charger-to-battery loss and day/night tariff split are shown, the cheapest covered hour becomes a saving, and the curve can overlay the previous session and the target or charger-power line. The power and price chart keeps its cheapest-hour bands and the electrical curves stay on the same session.

- **Selected sessions now show wallbox energy and cost, start and end SoC, provenance and confidence.** Each row is added only when the stored session or its samples supply the value; an unknown reading is left out instead of shown as zero.

- **Tyre history now keeps one series per wheel, converts pressure units and flags a slow leak without blaming a cold snap.** A refresh only adds a tyre row when a wheel changes by at least 1 kPa or an hour has passed, the read keeps a full year of hourly rows, and the Log shows a possible slow leak only when the other three wheels stay steady across the same window.

- **Windows now posts one daily summary for every unmuted car.** After the configured hour it reports per-car battery, range, charged energy, warnings, alarm and failed commands through the same quiet-hours, private-details and durable claim path; service due uses the selected car’s detail record when the provider supplies it.

- **Each car can now be muted for notifications, and the warning badge switch does something.** A
  muted car sends no banner and adds nothing to the taskbar warning badge, which follows the
  preference, the master switch and the live warning state instead of sitting unused in Settings.

- **Windows posts the charging, low-battery, planner-window and price alerts.** Charging start,
  completion and fault as well as low battery come from the reading change; the cheapest-window and
  price notices come from the projected planner and dedupe by window or hour.

- **Windows banners now offer the full quick-action set and keep the right car.** Lock, Unlock, Start climate, Resume schedule and Mute join Open and Dismiss; command actions route through the shared authority, and a press on a cold start rebuilds the car from an opaque reference without carrying a VIN.

- **The Now hero now follows every Appearance choice.** The title format, model and registration badges, reading placement, first reading and tray icon tint are consumed by the running surfaces instead of being stored without effect.

- **Windows Now attention rows now cover tyres, software and stale readings.** Each row opens the
  Car section that explains it instead of one generic "Open in Car" link, and a triggered alarm or
  low battery keeps its own row.

- **Windows Now limit cards are adjustable through assistive technology.** The focused card
  exposes a RangeValue action bounded by the limit the car advertises, and it sends through the
  same command intent as the pencil.

- **The Windows Now lock card now carries the age of the lock reading.** A missing reported-at
  timestamp still reads as unknown instead of borrowing another field's age.

- **Windows Now weather fills in feels-like, humidity, wind, a short forecast and air quality.** Open-Meteo supplies the details while the vehicle's own ambient temperature stays the current
  reading, and a field the API did not return is omitted rather than guessed.

- **Now can greet the owner by first name.** The greeting appears only when the owner greeting
  feature is on, privacy redaction is off and a provider actually reported a name, so cars
  with no reported name (including Volvo) show no greeting at all.

- **Windows Plan can add schedules to the reader's own calendar.** The opt-in write-back
  creates one event per active schedule in a Hisingen calendar, stores a stable key in the event
  note so a refresh or relaunch cannot add it twice, cancels when the page closes or the opt-in is
  switched off, and reports an unavailable calendar instead of retrying into a duplicate.

- **Windows Plan now edits the charge target, current limit and charging overrides.** Sliders,
  presets and a numeric editor send through the same command authority as Now, so consent,
  capability, cooldown and owner confirmation apply once, and Charge Now and Resume Schedule share
  that path too.

- **Windows Plan now carries the remote engine and vehicle software controls.** Engine start and
  stop appear for a car that advertises them, with a runtime choice, and the software card reads
  the car's own update state and offers schedule, install and cancel only when the scheduler would
  accept the write. Reduced guard is reachable beside them for cars that report it.

- **Plan reads a NexBlue charger's timer list.** The charger's site clock and normal-mode schedule items now reach the Plan charger rows, with offline, restricted, foreign-mode and malformed replies reported as unavailable rather than invented.

- **Windows can schedule, install and cancel a Polestar software update.** The three writes read
  the update id from GetSoftwareInfo (or the scheduler's own schedule), send to
  ota_mobcache.SchedulerService with the car's read grant, and refuse an update the car has not
  finished downloading before anything reaches it.

- **Windows ownership figures now have a shared input contract for the Period Report.** A new
  `VehicleOwnership` domain file validates a purchase price, purchase date and annual decline,
  reuses the existing depreciation calculator, and applies the resulting figures and basis line to
  a report input so the Log report can consume them without a second assumption model.

- **Windows Plan now lists saved routines and charger timers.** Routine rows come from the
  existing automation store and Run goes through the automation host's capability, consent, owner
  and receipt path. Charger timer rows use a host-neutral model so a direct-charger schedule read
  can fill them without inventing a vendor call; the NexBlue wiring point is recorded in the app.

- **Windows Plan now shows whether the car's timers match the plan and what the live band is delivering.** The
  timer row reports matches, differences, a queued car update or an unreported timer, and the live band
  appends the car or charger power and charger session energy when those readings are fresh.

- **Windows can start charging when the cheapest planner window opens.** The start goes through the
  shared command authority and a durable occurrence claim, so a relaunch inside the same window
  cannot send it twice.

- **Polestar Augmented mode now reads the Developer Portal and commands through Polestar ID without mixing their grants.** Portal telemetry mints its own M2M token, consumer identity and remote controls stay on the interactive grant, a portal-only session still lists the garage, and an imported `augmented` preference is honoured at startup. Consumer live streaming remains an explicit polling decision with the 30-second opt-in cadence and switch/suspend cancellation documented in `docs/windows/PROVIDER-VALIDATION-MATRIX.md`.

- **Polestar Developer Portal mode now connects instead of being refused.** Onboarding verifies
  the stored client ID and secret against the entered VIN, records the account for the next launch,
  and tells the reader to restart once. The portal mints its own M2M bearer and exposes telemetry
  only; remote controls stay hidden because the portal is read-only.

- **Windows Polestar sign-in now discovers the account's cars before asking for a VIN.** The regular flow signs in first, lists the garage and lets the reader pick a car when more than one is present; a typed VIN remains the fallback and the Developer Portal still requires one.

- **The live-provider validation matrix and Polestar polling decision are recorded.** The matrix names Polestar, Tibber, NexBlue and Perific passes, the Volvo interactive and Home Assistant live blockers, and the deterministic evidence for Volvo transport, charging history and command parameters.

- **Windows Volvo now reads statistics, brakes, lamp warnings, engine diagnostics and the per-vehicle energy capability list.** Each optional resource is requested only when an enabled
  feature consumes it, and the decoded values join the same snapshot as the existing telemetry.

- **Settings now shows a redacted API request log with clear and per-vehicle erase.** Each line
  carries only method, path, status and duration; query strings, headers, bodies, tokens, VINs,
  coordinates and addresses never enter the ring. Clearing removes the session log, and the
  per-vehicle action removes only the requests that named the selected car.

- **Price completed home charging sessions from their own samples and the stored market series, so a price change inside one session is not flattened to the last captured rate.** Covered by the focused regression tests and review.

- **Windows Garage settings now keep a fleet order and show the fleet at a glance.** Cars can be moved up or down and reset to discovery order, the panel shows shown, hidden, account and active counts, cached car thumbnails appear when the image cache has one, and a per-brand theme default sits between the per-car and global choices.

- **Windows Settings now edits the fixed electricity price and a structured grid tariff.** The
  rate page stores a fixed price and currency symbol, and the Grid Tariff destination chooses a
  market, operator preset or time-of-day rates and shows the fee that applies now.

- **Windows Settings can enable trip location history.** SQLite Storage & Data now has a Store trip
  locations switch, off by default and non-transferable, and clearing location data turns it off
  again.

- **Windows Settings exposes panel size, content density and presentation choices.** The Panel
  destination offers the five size presets, three densities, custom dimensions and close behavior;
  Vehicle Presentation and Menu Bar expose the imported label, badge, readings, layout and tray
  display keys instead of leaving them inert.

- **Windows Settings can enable the Smart Charging Planner and edit its inputs.** The Charging
  Planner destination now carries the feature switch, charger power, solar array details, planner
  auto-start and keep-awake controls, and the Charging Planner Alerts destination becomes reachable
  once the feature is on.

- **Windows Remote Controls now has one switch per command family.** Climate, locks, charging,
  timers, windows, locate, cabin cleaning and software controls each carry their own switch plus a
  capability or Volvo approval badge, and the page links to the authorized scopes.

- **Windows Tabs & Cards and Controls on Now now expose the macOS editing controls.** Tabs can be renamed, duplicated and given one of the stored icon names; each card offers its summary/full view and, on paginated History cards, a rows-per-page choice. Controls on Now show their saved position, move up and down, and explain whether a remote feature or the selected car blocks them.

- **Windows now shows the macOS shell notices for retained, stale and expired-sign-in data.** The
  banner is dismissible, offers an explanation, and returns only when the condition clears and a
  different notice is due, so last-known readings and expired sessions are no longer presented
  without a warning.

- **Windows shell gains the macOS notice banner, window memory, app menu and compact-panel return.** Retained, stale and expired-sign-in states now draw a dismissible banner with an explanation;
  the main window remembers its frame; the compact panel restores the main window when it closes;
  and the header menu offers refresh, settings, updates, About and Quit.

- **Windows shell regression notes add restart, Explorer, DPI and multi-monitor checks.** The new
  matrix records the automated suites plus the manual evidence still needed before a release claim.

- **Old charging sessions can now be priced from historical market slots.** A bounded backfill asks the configured Swedish spot, ENTSO-E or Tibber source for the exact unpriced-session range, retries at most every six hours, never asks for more than 31 days, and leaves a session pending when the series does not cover it.

- **Slow startups and unresponsive windows now leave timing evidence in the log.** Startup
  milestones mark each phase with its delta and total time, a watchdog reports UI stalls over
  two seconds while ignoring suspend gaps over five minutes, and refresh enrich stages over a
  quarter second are timed.

- **Tibber live home power now appears on the charging surfaces.** Each refresh reads the first
  frame of a fresh Tibber subscription (subscription metadata is fetched once per home and
  token thirty-minute window, and only wss addresses on tibber.com are accepted), so the home
  power line shows current import or export; a failed or cancelled read stays absent instead
  of showing a stale frame.

- **The compact panel now uses the stored tab set and the documented gestures.** Now and Controls
  switch inside the panel, History, Info, Settings and custom tabs hand their stored key to the
  shell, double-click expands and middle-click closes. Panel height, custom dimensions and the
  keep-open close behavior are unchanged, and the stored content density drives the spacing.

- **Command links can replay an already-offered vehicle command.** `hisingen://command/<verb>`
  supports the lock, climate, pre-cleaning, charging, windows and honk/flash intents, but only by
  selecting an intent the current projection already offered; scope, consent, owner confirmation
  and capability checks still decide whether anything is sent. Unknown or stale links show the
  normal refusal notice.

- **A tray command sent while the window was hidden now reports its outcome.** The result is still
  kept in the shell notice, and a native banner carries the same scrubbed sentence when the
  expanded window is not visible, so a send from the tray is never silent.

- **Jump lists now reach the main pages as well as individual cars.** Refresh, Now, Plan, Log,
  Car, Settings and the indexed fleet entries use fixed tokens, and a packaged launch writes its
  package AUMID instead of the unpackaged identity.

- **The header menu groups now also live in the native window system menu.** ALT+SPACE and the
  title-bar icon offer Refresh, Settings, Check for Updates, About Hisingen and Quit Hisingen, so
  the actions stay reachable without the in-app header. The Services and Window groups have a
  recorded Windows equivalent instead of an invented menu.

- **The command palette now opens the dashboard and switches cars.** It adds Open Dashboard
  Window, Previous car, Next car and one entry per visible car, with window-local
  Ctrl+Shift+Left/Right and Ctrl+Shift+1–9 shortcuts beside the existing Ctrl+K path.

- **Switch the tray label, panel size, density and animation from the tray menu.** The four shipped label styles preview in Settings, hidden figures are omitted instead of shown as dashes, and charge or remote-operation glyphs animate.

- **A background update check now leaves a persistent Update available row.** The tray menu and the
  compact footer show the notice until Windows reports no update or the reader dismisses it, and
  the compact footer's update button runs the same packaged check and install dialog as the main
  window.

- **The tray now offers Copy VIN, Open parking location in Maps and Open History Window.** Copy and
  Maps are withheld entirely when privacy redaction is on, and Maps also needs a consented
  Vehicle location feature and valid reported coordinates. The rows join the same accessibility
  action list as the command rows.

- **The Updates panel names its channel and shares one footer with the About surface.** The
  footer always shows the version, author, platform and the bound App Installer channel, and the
  panel now exposes the automatic-check, automatic-download and check-frequency preferences.

- **Volvo sign-in now accepts its developer credentials on the sign-in page.** Choosing Volvo with either account type shows fields for the client ID, client secret and VCC API key from the Volvo Cars developer portal; saving them stores the registration on this PC and starts Volvo sign-in immediately, with no restart and no environment variables to set.

- **A Volvo that cannot be reached now says why.** The availability reason and the reason
  codes behind degraded readings are no longer dropped during decoding: the Now exceptions
  card names the macOS reason (for example power-saving mode) instead of a generic
  "Unavailable", and the Car provider section lists each degraded field with the provider's
  own code. Unknown codes keep the generic wording, and readings without a reason behave
  exactly as before.

- **Compare home and public charging in Log.** See energy, cost and weighted prices for completed sessions with price coverage and separate totals by energy source.

- **Inspect a charging curve with the keyboard.** Move one sample at a time across linked charts and hear the selected readings with VoiceOver.

- **See how much electricity the house produced during charging hours.** Log compares matching Tibber readings, reports coverage and excludes public sessions.

- **Choose a compact summary on Now.** Keep readings, warnings and the first applicable control visible. Show All brings back the artwork and remaining controls.

- **Compare two date ranges or two vehicles in Log.** Open Compare periods in the period report to check distance, trips, charging energy, cost coverage and spending side by side.

- **Open period comparisons with ⌥⌘C.** When the Period Report card is visible, the shortcut opens the date ranges for keyboard editing.

- **Compare charging times in Plan.** Preview battery level, range and costs for immediate, low-cost and departure charging without changing vehicle settings.

- **See home charging windows beside vehicle timers.** Plan shows the paired charger’s active schedule on the next 24 hours and reads its times aloud with VoiceOver.

- **Save a settings profile with a layout.** Optionally include units, menu bar style and quiet hours. Existing layouts continue to change only the panel.

- **Search Log across trips, charging, commands and observed changes.** Press ⌘F to search the selected period, save filters per vehicle and open charging curves from the results.

- **Open a single matching charging session with Return in Log search.** The search updates with refreshed history and clears the query when screenshot privacy changes.

- **Review a maintenance entry before deleting it.** The confirmation shows its kind, date and recorded cost. Screenshot privacy hides the title in the log.

- **Review ownership costs in the period report.** Record insurance payments and see charging, maintenance, insurance and depreciation together with cost coverage and cost per 100 km or miles. Handover packs exclude insurance entries.

- **Now shows changes since your previous visit.** Expand Since last visit to compare battery level, range, charging and warnings for the same vehicle. Comparisons stay in memory and disappear when you erase the vehicle.

- **Check electricity and solar forecasts together.** An opt-in test runs a departure preview with public SE3 prices and Stockholm radiation data without accessing a vehicle account.

- **Check when the vehicle reported each reading.** Select the time in Now to see individual report times and the last app check. Shared missing timestamps appear once.

- **Save and restore named layouts.** Preview the tabs, cards, columns and shared Now controls in Settings before applying a layout.

- **Review energy connections alongside your vehicle accounts.** Open Connected Services to see charger and meter status, refresh their readings or go straight to supplier and rate settings.

- **Review permissions in Privacy & Data.** Check notification, calendar and accessibility access, open the relevant settings and review remote command permissions.

- **Jump to a settings search result or return to recent changes.** Use the menu beside Search to open a matching section. Clear the search to see up to five recently changed sections.

- **Choose where to go after sign-in.** Quick setup can open the garage, units, menu bar, notifications or home charging settings when you select Done.

- **Compare grid prices and solar output before departure.** Plan shows each window’s average rate and potential solar contribution, adds a price chart and solar forecast for European spot zones, and keeps prices visible at the charge limit.

- **Choose the first control on Now.** Set a shared order or customize the selected cards and their order for each vehicle.

- **Check vehicle timers before saving.** Plan warns when a new charging timer could interrupt the paired home charger’s next 24 hours.

- **Inactive accounts have a Remove button.** Settings, Accounts can now delete a saved sign-in without
  switching to it first. Hisingen also asks the provider to end that session where it supports it.
  Vehicle history stays.

- **History can be backed up every week.** Choose a folder under Settings, Backup. Hisingen keeps the
  last four copies and one a month for a year.

- **Choose how the Log draws your charge levels.** Settings, Appearance, Panel now has a Charge
  level chart choice: daily range bars, a battery timeline, one bar per charge, or charging habits.
  Automatic uses daily bars for periods up to 45 days and habits for longer ones. Pointing at a
  charge shows its time and levels. These replace the slanted lines, whose markers collided when
  two charges were close together.

- **Charts that say what they show.** The charging curve, charging by location, tyre pressure, battery
  health, the electricity price and Tibber's house energy open in a new design that leads with a
  sentence, such as the cheapest four hours or the tyre that is losing air, and highlights only that.
  The sentence is left out when there are too few readings to support it. The earlier drawings are in
  each chart's menu.

- **Choose how each chart is drawn.** Charts in the Log, the electricity price chart and the signal
  chart have a menu with one or two other views, such as a weekday by hour grid, one chart per tyre,
  power by charge level, and distance against last month. Each chart remembers its choice, and
  settings exports include them. Six charts open in a new view: driving patterns, consumption against
  temperature, charging by month, battery level, battery health and tyre pressure. The earlier drawing
  is in the same menu.

- **Automations can react to battery level, the cable and the electricity price.** Schedules, places
  and these triggers can also run a saved routine, as long as no step needs your approval.

- **Release builds can use the data protection keychain.** Set `PROVISIONING_PROFILE` locally or the
  `MACOS_PROVISIONING_PROFILE` secret in the release workflow. Existing items move on first use.
  Without a profile the app keeps using the login keychain, and a diagnostic export says so.

- **The Charging Planner can finish before you leave.** Set a Ready By time, a minimum charge to
  reach at any price, and allow up to three separate cheap windows. Automatic charging also follows
  the household cap now.

- **Edit or delete NexBlue timers and set Zaptec installation current.** NexBlue checks the schedule before saving and verifies the result. Zaptec owners can confirm a shared current limit for all chargers at a manually managed installation.

- **Choose an Easee Equalizer in Electricity settings to see grid import and export alongside charging power.** Hisingen uses your connected Easee account and leaves load balancing to Easee.

- **Easee chargers can keep nightly charging hours themselves.** Set them under Controls, Charger
  Schedule. The hours are stored on the charger, so the Mac can sleep.

- **Direct Easee chargers receive live power and status updates over SignalR.** Polling continues when the stream drops.

- **Shortcuts has five home charging actions.** Get the electricity price, the cheapest window or the
  charger's status, and start or pause the charger.

- **Automatic charging with ENTSO-E.** Confirm auto-start for your selected bidding zone in Plan Automations. Hisingen reuses published prices and completed Perific hours across launches.

- **A feature guide with screenshots.** `docs/features.md` explains every feature in the macOS app,
  where to find it and what it needs. The README shows screenshots under each feature group.

- **The Home Assistant component can be installed with HACS.** Add this repository as a custom
  repository. The component moved to `custom_components/` in the repository root.

- **Polestar Journey Log files can be imported.** Imported trips replace the parts of detected trips
  they cover, so no distance counts twice.

- **The Log tab can make a mileage log.** Add trips Hisingen missed, write places and a reason on
  each trip, set a rate and export a CSV with the amount per business trip.

- **Yearly totals that outlast detailed history.** Log compares distance, charging energy and cost by calendar year. Monthly totals stay after samples and sessions age out, and are included in the JSON backup and removed when you erase the vehicle. Battery-health readings are now kept for ten years. History already deleted by an earlier version cannot be recovered.

- **Alerts can also go to your phone.** Send them through ntfy or your own Home Assistant. It is off
  until you choose one.

- **The Home Assistant component can charge from spare solar power.** It moves the charger's current
  with what the house exports, through Easee's temporary limit or a number entity. Start it with the
  `start_solar_charging` action.

- **Text Size makes everything in Hisingen easier to read.** Choose 100, 110, 125 or 150% in Settings,
  Appearance, Panel, or from the menu bar icon's menu. It applies to the panel, Settings and the charging
  mini panel, and from 125% cards stack in one column. The smallest text is now 10 pt instead of 9.

### Changed

- **Charger outages stay diagnosable after redaction.** NexBlue, Perific, Tibber and
  Home Assistant unavailability lines now carry a public error kind and transient flag, with
  only the vendor detail kept private, so the next unified-log export tells unreachable apart
  from refused without leaking tokens or account text.

- **Plan now names its groups, cards and disabled reasons for assistive technology and shows real loading, empty and no-control states.** Each card carries a state-aware accessible name, disabled controls explain why they cannot be used in the current car and account, the page has one keyboard order, the day ruler and price chart expose text descriptors, every open receipt is drawn, and retrying a read works without a command host.

- **Grid tariff month, weekday and region rules are adjustable.** Custom tariffs now keep their selected months and weekday rule, and published presets are filtered by the chosen grid market.

- **Vehicle Data settings reflect support and powertrain.** Unsupported features are badged, and battery capacity/WLTP references are hidden for combustion vehicles.

- **Weather settings explain location consent.** The Weather vehicle-data switch now describes the rounded location consent it relies on instead of behaving as a silent no-op.

- **Car activity history now reads all stored charging sessions and trips, and Car export prompts include an explicit message when no window is available.** Covered by the focused regression tests and review.

- **Car activity history now includes the latest vehicle activity and remote command receipts.** Empty,
  loading and unreadable states are distinct, and the section links to the Log history.

- **The factory passport CSV is now a window-sticker export.** It carries nickname, build, equipment
  and battery serial, equipment sources and the exact export time, and no longer offers a dead award
  passport action.

- **Successful vehicle commands no longer appear as warnings in the log.** Every dispatch outcome was written through the exception channel, so deliveries looked like failures in support logs; only non-success outcomes are logged that way now, and the receipt ledger remains the success audit trail.

- **Background faults that were silently swallowed now log once at their stage.** App-layer
  catches record the exception before their unchanged fallback (expected cancellations stay
  quiet), and the planner and refresh coordinator report faults through the diagnostic
  callback they were given.

- **Full-history exports now stream to the chosen file in every format.** CSV/TSV, JSON, text and GPX saves previously materialised the whole document (and several copies of it) in memory and only then wrote it; rows now render line-by-line through an audited writer that completes its privacy audit before the file is opened, so blocked exports cannot truncate the target and large histories no longer spike memory.

- **The floating charging panel now shows the charge details the other surfaces show.** Target,
  power, remaining time and current limit are joined into its detail line, and a cached or offline
  reading says "Last known readings" instead of looking live.

- **Steady-state refreshes no longer reread and reparse the entire history.** Trips, history families and the core consumption/session/sample sets are fingerprint-cached (database write revisions make the check O(kinds)), consumption payloads parse once instead of three times, and the history recorder writes slow families only on real changes instead of every refresh.

- **The Windows literal audit now exempts single-token patterns and key fragments.** Glob
  patterns, continuation-key fragments and filename templates are recognised as non-copy like
  stored identifiers, along with the equipment-matching, dump-directory and diagnostic
  fallback fragments the new code added.

- **Windows notification sounds now cover attention alerts as well as urgent ones.** The native
  publisher keeps audio on for charging problems, low battery, slow charging, charger connection,
  plugin reminders and climate changes, while remaining gated by the master Sounds switch.

- **Windows Now now matches the macOS defaults more closely.** The first run shows Locks, Climate
  and Charging instead of all nine controls, the hero uses the car model rather than its nickname,
  and a non-electric car no longer draws a battery figure.

- **All nine quick controls are now always drawn on Now, each with its real reason when it cannot send.** Only the chosen and currently-applicable controls appeared before (often just locks, climate and charging), and blocked tiles carried a generic authorization message; the full catalog renders in order with feature, consent, capability and stale-data reasons, while send permission itself is unchanged.

- **Real-time updates now shorten the refresh cadence.** With the RealTimeUpdates feature on, a
  healthy car refreshes every 30 seconds instead of the ten-minute idle interval; charging and
  climate keep their faster cadence, and polling remains the fallback transport.

- **Windows Diagnostics now includes the redacted API log and the Tabs & Cards sidebar groups match macOS.** The log list filters by endpoint, status or provider, shows the full redacted line, clears from the host when a handler exists and says so when the list is empty. Diagnostics now declares the Updates section it is listed under, alongside the new Tabs & Cards and Features sections.

- **Windows settings now take effect beyond the Settings page.** Per-command remote toggles gate the
  command authority, the compact panel uses the saved size and close behavior, and the tray label
  follows the saved battery/range/icon-only choice. Remaining presentation keys are still being
  wired into their consumers.

- **Windows Settings now signs in Easee, Zaptec and NexBlue accounts and asks before requesting Volvo's restricted scopes.** Direct accounts keep only the account id in preferences and put the password or refresh token in protected storage; the Volvo restricted-scope opt-in defaults off and the read scopes remain when it is declined. The sign-out erase key adopts the macOS spelling with a one-way alias, and the account page shows the read-only Data Portal budget plus an honestly disabled demo switch.

- **The Windows tray menu now follows the car instead of dumping every command.** Quick Controls
  shows only the useful half of each pair (lock or unlock, start or stop climate, charge or stop),
  adds Timers, Software Updates and Charge Locations submenus, and keeps temporary gate reasons on
  the rows. The tooltip lists the fleet with per-car lock, fuel, range and sign-in state, the
  accessibility actions mirror the enabled menu rows, and privacy redaction masks identifiers
  instead of emptying the car section.

- **Updates now surface without opening Settings.** When automatic checks are enabled, one
  startup check posts the same notice a manual check would, and the Updates destination always
  names the version, author and platform instead of hiding them behind channel availability.

- **Compact-panel tabs now show Plan, Log and Car data inside the panel.** The tab content
  for those surfaces renders in the compact panel itself instead of depending on the main
  window's pages.

- **The Doors & openings diagram now draws the car the way the macOS app does.** The placeholder rectangles and wheels floating below the body are replaced by the macOS side-profile silhouette with its fitted door, window, hood, tailgate, sunroof and flap panels; only panels the car reports are drawn, and an open or ajar panel takes the warning fill as before.

- **Diagnostics gained an offline coverage count.** The CLI `coverage` verb reports
  charging-session, trip, odometer and battery-health counts read-only, and the startup log now
  records the binary version; `HISINGEN_DATA_DIR` can point the app at a copied data directory
  for offline checks without touching live data.

- **Find related readings in Car.** Filter by overview, vehicle health, parking and access, battery, specifications, service or diagnostics. Empty groups stay hidden.

- **Read vehicle details before identifiers.** Car keeps the VIN and registration under Vehicle References, hides them in screenshot privacy mode and gives small vehicle outlines stronger contrast.

- **Use the full panel width for settings on compact screens.** Search highlights more appearance controls and moves to matching rows when they appear.

- **Open account settings while waiting for the first reading.** When no refresh is running, the panel offers a retry or explains why it must wait.

- **Keep vehicle identifiers out of handover packs by default.** Choose to include them in the save panel. Hisingen checks screenshot privacy again before writing the files.

- **Give vehicle warnings priority on Now.** While a warning is visible, running controls keep a thin activity mark and their written status. VoiceOver reads pending confirmation once.

- **Preview charging for a different departure date and time.** Select the time in Plan, check the estimated finish or refresh missing readings, and reset the preview without changing the vehicle schedule.

- **Polestar setup puts browser sign-in first.** Expand the email and password option for manual sign-in. Combined accounts and verification recovery still show the fields directly.

- **Now explains why remote controls are disabled.** Missing cabin cleaning and window readings appear as unreported. The compact panel leaves more room for controls and marks warnings with an icon.

- **See when you can refresh again.** Plan and the footer explain a pending refresh, a lost connection, a sign-in requirement or a provider pause.

- **Read validation errors at label size.** Sign-in and settings forms keep the error symbol and spoken announcement.

- **Leaner, safer provider and utility API usage.** Polestar gRPC keeps its pooled HTTP/2 connection after normal first-snapshot reads, the Data Portal caches slow charging and timer endpoints, Volvo requests stop locally after a 429 and refresh command availability after a command, Tibber prices skip the history query when today and tomorrow already cover the range, Perific history fetches only the new hours, Home Assistant polling relaxes while the WebSocket is live, ENTSO-E and Electricity Maps cache longer, Open-Meteo weather is shared per location, Easee reports current and voltage by input terminal, and Windows fixes the Polestar odometer path and battery capacity scale.

- **The vehicle domain no longer imports the Network framework, and the Polestar capability reader is split by family.** Host parsing moved to Support so the Domain layer's dependency
  rule holds literally, and the 1,620-line gRPC capabilities file is now validators and
  transport fetchers, charging and climate fetchers, and parsers in three files.

- **Widget, design and CI documentation now describe the shipped surface.** The widget and
  Control Center docs list the large widget family, thirteen controls and interactive buttons
  the build ships, DESIGN.md reconciles the panel surface story and its documented exceptions,
  and the remote-controls guide states the confirmation policy for each surface.

- **The baseline schema DDL now sits in one named literal.** `createTables()` was mostly a 264-line SQL string burying the migration orchestration below it; the literal moved to `baselineSchema` unchanged, with the fresh-versus-migrated parity tests still pinning it against the migration blocks.

- **Session completion now takes one value instead of twenty parameters.** `completeChargingSession` bound its UPDATE from a 20-argument list that mirrored the table column for column; the values now travel in a `ChargingSessionCompletion` struct with the same defaults and the same column order, so a misordered argument can no longer bind to the wrong column silently.

- **CI no longer depends on hosted Intel runners, and release versions cannot drift apart.** The x86_64 build, test and packaging legs now cross-build on arm64 runners after the Intel
  retirement, branch protection defaults to the ci-required aggregate, the appcast seed matches
  the published feed, and a portable check fails when the prepared changelog and bundle versions
  disagree.

- **The quick-controls menu is built in one testable place.** Its Volvo and Polestar entries were constructed inline in the presenter with no test coverage, so a dropped or reordered row would ship silently; construction now lives in `quickControlsMenu(for:isVolvo:preferences:target:)`, pinned by characterization tests for both brands and for a Polestar without OTA or air-quality data.

- **Dependencies are on their latest patch releases.** swift-nio 2.105.3, swift-collections 1.7.7 and setup-node 7.2.0 in CI.

- **The documentation is rewritten and checked against the code.** The user guides, policies,
  architecture, API, development and operations pages are shorter and no longer describe removed
  behaviour. Automation and the manual home charging checks have pages of their own.

- **The Ellevio preset has no peak-power fee.** Ellevio removed it, so the preset now uses the
  fixed fee for your fuse size and the transfer fee. A saved preset moves over and keeps a fixed fee you typed.

- **Home energy refreshes use fewer requests.** Tibber fetches the energy card in one request and reconnects after sleep or a silent stream. Home Assistant filters updates to paired entities. Easee renews sessions with refresh tokens, NexBlue loads charger names in batches, and Electricity Maps pauses requests after a rejected key or a rate limit.

- **Charge Limit and Current Limit have minus and plus buttons.** Tap to the value you want in either
  direction and Hisingen sends it once, about a second after the last press. The old card could only go
  up, sent every press, and jumped back to 40% after the maximum.

- **Log and Car are shorter and their headers line up.** Reference sections fold to one row that names
  what is inside, search and one menu replace the row of icons, and filters that do not fit move under
  More instead of being cut off.

- **Old data comes with a Refresh button.** Now, Log and Car offer it beside the age of the reading, and
  Now says once that the controls need fresh data instead of repeating it on every card.

- **Preference dictionary reads go through one helper.** Twenty-seven typed `dictionary(forKey:) as?` casts across the preferences extensions now call `PreferencesStore.map(_:)`, so the cast contract lives in one place; the remaining untyped `[String: Any]` reads (page sizes, service dates) keep their shape.

- **Keychain presence bits are maintained from one account table.** Each single-value Polestar account and its defaults presence bit were paired by hand-written literals at eighteen sites, so a copy-paste slip could mirror one account's writes into another's bit and hide a live session; the pairing now lives in one `PresenceAccount` table behind presence-aware save, read and delete.

- **Settings, Electricity shows what a kWh costs you now and what it is made of.** Market or Tibber
  price, markup, tax, VAT and grid fee add up to one total. The grid fee is entered once, under Grid
  Tariff: chargers no longer ask for it. A fee already saved with a charger keeps working until you
  choose Use Grid Tariff instead.

- **The README now covers installation, compatibility, privacy and support in one short page.** It
  states which vehicle interfaces are official, where each kind of data goes and what the Windows
  app still lacks. The screenshot tables for every card and Settings page moved to
  `docs/card-reference.md`.

- **Security and retention documents match the app.** They now describe the pinned dependencies, how remote commands are confirmed, and which history the weekly pass deletes and when.

- **Account, setup and Tabs & Cards are easier to follow.** The sign-in form opens only when an account
  needs it. First-run setup is one list of three choices that each say what they allow. Tabs & Cards
  has drag handles and larger buttons, with moving and renaming in one menu, and the card that was
  called Attention is now Reading Problems.

- **History reads no longer queue behind writes.** The remaining standalone SELECTs (sample thinning and cap checks, wallbox sync cursors, and the custom-theme list) now run on the WAL read handle instead of the writer connection, so a history scan cannot block a charging-sample write and vice versa.

- **More complete vehicle readings.** Polestar keeps separate trip and charging energy figures, shows conditioning details and reuses cached readings without spending request quota. Volvo shares simultaneous command and energy capability checks and reports unavailable fuel, tyre, brake and lighting readings.

- **The privacy and security documents now say which outside services are on by default.** Vehicle
  Weather, Vehicle Location and update checks start enabled, and the documents called them opt-in.
  They now name the setting that stops each one and note that Open-Meteo gets rounded coordinates.

- **The charging planner reuses sunlight forecasts from vehicle weather.** When the locations match and no panel angles are needed, the planner can skip a second request to Open-Meteo.

- **Windows limits provider requests.** On Windows, charger refreshes fetch only paired Home Assistant entities, charger sign-ins honor Retry-After, and Volvo and Polestar refresh up to four optional readings at once. Volvo skips fuel requests for known battery-electric cars and reuses other fuel readings for five minutes.

### Fixed

- **Widget snapshots survive a missing folder and report why a write fails.** The writer
  creates the App Group directory before the atomic write, retries once without staging when
  the staged write is denied, and logs whether the folder exists and is writable so the next
  export tells a missing folder apart from denied access.
- **A retried widget snapshot write is verified before it counts.** When the staged write is
  denied and the writer falls back to a direct write, it reads the bytes back and removes a
  partial file on mismatch, so a torn snapshot can no longer pass as written.

- **Plan now carries NexBlue repeat days through the charger schedule model.** The parser reads repeat-day lists from charger timer rows, and the row model preserves them so the Plan surface and retries can show and restore the saved schedule instead of dropping its days.

- **The Plan charging planner now runs from its own minute controller with one committed window.** It requires the Smart Charging Planner permission and a price source, plans with the car's live charging power, uses the first future slot when no price covers now, falls back from Tibber to the Swedish spot series, and refuses a window that the household demand cap cannot hold. Start and stop are sent once at the window boundaries, a relaunch inside the window neither repeats the start nor forgets the stop, refused sends are retried a bounded number of times, and the sleep assertion follows the committed window.

- **Plan now anchors Plan receipt retry in its matching control.** Climate, window, tailgate, charging and engine commands retry through their card instead of being masked as lock commands, and engine stop stays disabled until the car reports the engine running.

- **Notification and update permission pages stay reachable.** Direct controls for notifications and update checks remain available when either feature is currently disabled.

- **Overstay fee rules keep per-rule currency and charger precedence.** A charger-specific rule is applied in preference to a location rule, and each rule round-trips its own currency symbol.

- **Resetting preferences lives on the Backup page.** A reset action was added beside export and import, and reset shortcuts keep their saved bindings.

- **The custom-theme editor filled the Appearance page with three full colour planes and pushed Save below the fold.** The editor is now a collapsed "Custom theme" expander; each colour is a label, hex field, live swatch and a Pick button that opens the plane in a flyout. Off toggles also gained a visible track and knob instead of relying on knob position alone.

- **Windows automation now runs a rule when the reader asks and reports the real gate when it cannot.** Run now forces the saved rule without claiming the schedule fired, disabled reasons name a missing capability, write grant or selected vehicle, recurring reports post a completed-window banner through the existing notification policy, and broadcast skip lines show a VIN tail only when privacy redaction is off.

- **Import the complete macOS backup session, warning and remote-command fields, and re-import without creating duplicate rows.** Covered by the focused regression tests and review.

- **Keep a lifetime battery-health trend instead of every refresh.** Readings are milestone-gated, the chart and projection use the full history, and parked drain is shown as a floor on unplugged no-trip stretches.

- **Battery-health trend fitting now samples dense histories instead of fitting every point.** Theil–Sen compares every pair of points, so a long-lived health ledger could allocate hundreds of megabytes and freeze the Log page; trends now fit an evenly spaced sample of at most 400 points, matching the charts.

- **Windows Car brake-pad rows now read the Volvo brake status the provider already decodes.** Front
  and rear pads show Normal or Low from `frontBrakePadStatus` and `rearBrakePadStatus`, and a
  provider that reports a wear percentage still shows that figure first.

- **Car diagrams read from domain states rather than English words.** The side profile includes the
  sunroof, fuel flap and charge lid, indirect TPMS is named as a warning-only source, and opening,
  tyre-corner and report-link names are exposed to accessibility tools.

- **Every Car export failure now shows a notice.** A cancelled picker stays quiet, while a missing
  window, picker error, write failure or unwritable handover folder is reported instead of looking
  like a successful save.

- **Windows Car freshness follows each reading's own report time.** Door, tyre, health, location,
  climate, connectivity and software rows carry the vehicle's timestamp rather than the fetch
  instant, so a mixed snapshot no longer looks uniformly fresh. Distance and climate figures use
  the saved distance and temperature units.

- **A successful car gallery refresh is no longer recorded as a warning.** Listing the available renders is diagnostic information, so it goes to the informational log and no longer appears beside real failures.

- **Respect each Car data feature's own switch and show lock, window and software controls only when the command authority admits them.** Every section now has an explicit feature/content gate, and Car command cards route through the same authority, owner challenge and provider sink as Now and Plan.

- **A Car page opened from a jump target drew its hero and VIN at zero height until the window was resized.** The page's empty state was measured first and the filled state changed visibility during the same layout pass, leaving the adaptive columns with stale slots. The page now asks for a clean measure after the header appears, the columns place a newly visible child instead of arranging it at zero size, and the title draws the model and year with the same separator as Now.

- **Car keeps parity for cards, fields and diagnostics.** The header and VIN follow the Overview card and filter, the jump menu lists command cards, provider interior images and Volvo fuel, gearbox and steering fields flow through, usage mode is separate from availability, and unreported battery diagnostics rows are omitted.

- **Complete the Car tab's composition, hero gallery and privacy behavior.** Sections follow the saved order and filter, the hero supports angle selection and image actions, Copy VIN refuses instead of copying a redaction notice, withheld locations say withheld, and a resting car reads asleep under the Mac freshness rules.

- **Car page reasons, warranty rows, card headings and specification section titles now resolve through the shell string table.** Missing-vehicle reasons, warranty cover and format text, capability titles, the identity/service/battery labels and every specification heading have resource keys in all 15 shipped languages, so untranslated values fall back to English instead of living only in code.

- **The Car report and handover cards no longer repeat the action menu with placeholder text.** Those sections pointed readers at buttons that already live in the Report menu, so they were removed; the vehicle report, share, PDF, handover pack, folder export and passport actions keep their menu rows.

- **The Car page now shows the full VIN unless privacy redaction is on.** The VIN line used to mask the middle unconditionally; copy, the report and the handover export still take the same value, and redaction keeps showing the withheld marker.

- **The Polestar charge target now reaches Plan, Car and the planner.** The projection read only the Volvo target key while Polestar publishes its target under a different key, so the target showed as unreported and its slider stayed hidden for every Polestar car.

- **Keep a completed charging session's energy when a poll gap or missing power reading interrupts integration, falling back to the battery-level gain.** Covered by the focused regression tests and review.

- **Chart hover now shows data everywhere in the plot, for every series at that position.** Both chart canvases had no background, so pointer events existed only exactly on drawn ink and died in the empty space between points; with a transparent hit surface, binary-search scrubbing, grouped readouts, keyboard stepping and cleaned-up exit handling, hover works at any DPI and the charging curve gained hover at all.

- **Windows CI now enforces real test-count floors and executes the P0 parity gate.** Each assembly previously passed with a single discovered test and the parity gate was only named in a text file; the gate now requires at least the current succeeded counts per assembly and runs the 55/193 parity vectors on every build.

- **The Windows CLI now speaks one JSON dialect and accepts a VIN suffix.** Vehicle rows use
  camelCase, write results carry the resolved vehicle name and provider outcome, a rejected parse
  repeats the usage block, and `--vin` matches a suffix or the selected car's name. The text list
  also shows each command's state, gate reasons and refresh note instead of only the heading.

- **Count acknowledged commands as successes in the command audit.** Commands the car cannot prove from telemetry, such as timers, no longer show as permanent failures.

- **Count confirmed, completed and successful command receipts as successes, and show failures, latency and per-command totals in Log.** Covered by the focused regression tests and review.

- **A UI hiccup while sending a vehicle command can no longer block all later commands.** The one-command gate was acquired before its try block and released after UI feedback, so a synchronous throw there leaked the gate until restart; every dispatch path now guarantees release.

- **Check remote-command grants per provider and command so Polestar charging, timers and software controls work with the ordinary read grant, while Polestar locks/climate/windows still require command authorization and Volvo climate keeps the standard read grant.** Covered by the focused regression tests and review.

- **Polestar command outcomes now keep accepted, delivered and completed apart.** The provider
  maps each status the way the macOS client does, the receipt ledger stores the stage, and the
  notice, receipt card and tray say which one the service actually reported instead of showing
  every success as delivered.

- **Command schemas now match what each provider accepts, and a charge-target change can be undone.** The global timer advertises start/stop without weekdays, the climate timer advertises a ready time and weekdays without a stop time, saved-place current limits accept 0–64 A, and undo restores the target captured before dispatch instead of guessing.

- **Windows no longer installs an empty default command sink when provider wiring is missing.** The composite returns no sink when neither provider exists, keeps each provider on its live sink, and the App composition test proves a missing pair cannot masquerade as a working command path.

- **The compact panel now shows the full quick-control catalog with each reason.** Blocked
  controls draw disabled with their gate named instead of being silently absent, and only the
  Now tab switches in place while Plan, Log and Car delegate to the main window.

- **Demo data can never be persisted or used for commands on Windows.** The demo vehicle stays
  labelled as demo and stores reject it before any history write; the account panel keeps demo mode
  explicitly unavailable.

- **Log redaction no longer mangles ordinary words or passes secrets through on parser failure.** The VIN-shaped mask ate parts of labels such as `RefusedFutureVersion`, and the credential redactor returned its input unredacted when its parser failed; both now fail safe, and startup crashes before the log is installed are recorded too.

- **Dialogs opened in the system theme with the stock accent while the app was light and monochrome.** Every ContentDialog created by the shell, Settings sections or the main window now takes the window's current theme and the app's primary and outlined button styles through one shared helper.

- **Merge a direct-charger report into the vehicle's charging session instead of dropping its metered energy or inserting a duplicate row.** Covered by the focused regression tests and review.

- **Controls and cards no longer disappear when a reading is dropped.** Drawn tiles keep their
  last-known classification after a profile expires while executability stays strictly gated,
  openings and weather support latch until switched off, and older presentations for the same
  car are dropped instead of overwriting newer ones.

- **Cascade the tyre pressure unit when the distance unit changes.** Miles starts on psi and kilometres starts on kPa, as in the Mac app.

- **Windows applies the chosen grid tariff to the prices the planner reads.** Tibber slots gain the
  transfer fee for their own span, a charger's flat network fee is used when no tariff is set, and
  the Ellevio capacity-peak ("effektavgift") preset can bill the three highest distinct-day peaks
  with the night weighting.

- **Windows Home Assistant chargers now use the device serial as their id when the registry provides one.** The NexBlue entity prefix remains the fallback only when no serial exists, and power units such as "KW" match case-insensitively.

- **Windows prices a Perific house meter instead of only listing it.** Refreshing a meter reads its
  recent registers, prices each hour from the real Tibber or market series, and reports the energy
  and cost only when every imported hour carries a price.

- **Windows no longer prices a non-SEK Tibber home as if it billed in kronor.** The series is converted only with an explicit SEK rate; otherwise it is refused with its own currency visible and contributes no price to the SEK planner or session costs.

- **Add direct Notifications and Update Checks switches to Vehicle Data.** Both feature gates can now be turned on from Settings instead of only through an imported archive, and their destinations stay reachable.

- **Remove cars the provider no longer lists and select a remaining car instead of keeping a sold car active.** Hidden or detached preferences stay independent of the provider's current list.

- **Windows can now erase every local data tier from Settings.** The full erase removes both history
  ledgers, command receipts, cached car images, the diagnostic log, all per-vehicle preferences and
  the sign-in browser profile, and drops cached readings so nothing erased keeps answering from
  memory. Connected accounts are kept, matching the macOS erase.

- **Windows garage scans reconcile cars added to an account.** A new car appears after the next
  scan, selection stays on the active car, and detached/hidden state remains independent of discovery.

- **The planner now prices the grid company's transfer fee.** The saved grid tariff's per-slot fee
  is added after the spot, fixed or night series and after hourly conversion, so the cheapest
  window and its cost include the fee once; the fixed other-charges amount stays inside the retail
  price and is not repeated.

- **A headless Windows CLI command needs only its explicit confirmation.** A command sent with
  `--confirm` from a terminal no longer waits for a window-bound prompt it cannot own; the running
  app still asks Windows Hello when it has a real owner window.

- **Car hero images no longer accumulate in the temp folder without bound.** Every distinct image URL wrote a new file that was never evicted; the cache now caps file count and total size, sweeps leftovers from earlier sessions, and releases the sign-in browser process deterministically on close.

- **Stop silently truncating large history ranges and show the command-audit success rate from the recorded outcomes.** Covered by the focused regression tests and review.

- **Charging cost now follows the stored place and the reader's own edits.** A session marked
  public keeps its saved price instead of being re-priced from the home spot series, and a cost
  or tariff entered by hand outranks both the charger total and the automatic rate. The Log
  summary also separates home and public energy through the existing home/public split.

- **Departure readiness is judged at the chosen assessment time with the estimate the car reported.** The
  verdict uses the reading's report timestamps rather than its fetch time, and a Polestar
  minutes-to-full figure is no longer presented as a time-to-target estimate.

- **Send Home Assistant service calls with `return_response` as a query flag, and keep the component-missing message so the plan editor can offer installation.** Covered by the focused regression tests and review.

- **Oversized history imports are refused before the file is read.** The importer read the whole picked file and only then applied its 50 MB cap to the allocated string, so a multi-gigabyte wrong file could exhaust memory first; the size check now runs on the file itself.

- **Jump-list identity now follows the installed package.** A packaged launch keeps the package
  AUMID instead of overriding it with the development id, so the taskbar button and its jump list
  stay under one identity; unpackaged builds keep the stable development id.

- **Portable launches no longer log a package-identity failure while building the jump list.** The packaged AppInfo lookup is only attempted when the process actually has a package identity; unpackaged builds keep their stable development AppUserModelID.

- **The Windows literal audit counted localizer delegates, switch values and stored identifiers as untranslated copy.** It now recognises `Func<string, string, string>` key/fallback helpers and exempts preference, telemetry and wire values, case/switch arms, resource keys, file names, unit formats and real SQL statements. The remaining visible copy — export tables, Log summaries, XAML labels, plan/settings notices and command messages — is behind resource keys, so the audit passes with 339 reviewed baseline entries and 0 new literals; the stale baseline entries were retired. Translation/native review of that copy remains the separate L10N-01/02 pass.

- **Localized resource text was used to compare persisted values.** Open-warning detection compared the stored `Active` state and cable detection compared the stored `Cable connected` note against translated resources, so both checks failed outside English; the Settings vehicle-data rows also used a translated value as a preference-key suffix. The comparisons now use the raw persisted values, the warning rows map `Active`/`Clear` through resources for display, and the tuple key stays an identifier while the visible labels remain localized.

- **Windows local data includes notification claims in statistics, backup and restore.** Restore also verifies each store's schema version before replacing it.

- **Windows Log plots state of health, not usable capacity, when a reference pack size exists.** Reported
  usable capacity is divided by the reader's configured capacity or the model reference, the display is
  capped at 100 %, and a raw capacity stays visible when no reference is known.

- **The Log group chip says Cabin instead of Climate.** It uses the existing Cabin resource and
  still selects the same air-cleaning, air-quality and cabin-temperature group.

- **Log charts keep their existing cards when a refresh repeats.** The page attaches each chart card only when it is not already hosted, so a second projection cannot reparent a live element and abort the Log update.

- **Log charts now follow the saved card composition and the reader's units.** Hiding a card removes only its chart, the odometer and monthly-mileage cards no longer disappear when another driving card is off, distance over time always comes from inferred trips rather than an odometer delta, and plotted pressure, temperature, fuel, consumption and speed values are converted before they reach the axis.

- **The Log command audit lists every receipt for the period.** The history reader supplies the
  whole per-vehicle ledger and the Automations section no longer stops after five rows; the
  command export uses the same complete list.

- **The Log export section stays visible with an honest disabled Save reason.** It follows the
  composed Reports card rather than the selected period's data, and Save names loading, an
  unreadable history or an empty data set instead of disappearing.

- **Log export failures now say what actually failed.** A denied folder, a missing folder, a full
  disk, an unreadable history and a failed picker each give their own actionable message instead
  of one generic writing error.

- **The Log fuel rows now follow the reader's fuel volume and economy units.** Fill volume divides liters by the chosen volume unit, fuel economy converts from L/100 km through the shared policy, and the price row multiplies the per-liter price into the same volume unit.

- **The Log summary kept "Energy charged" and the charging cards over Driving, Cabin and Status lists.** The summary now follows the selected group: Driving reads distance driven over its trip count, Cabin/Activity/Status hide the charging headline, and each group shows only the cards that belong to it. Manual records stay disabled until the history read finishes.

- **Log period/group radios, card composition and search now actually respond, with bounded lists.** Radio templates used a handler pattern the template never delivers, so switching did nothing; summary cards were gated off under All, ignoring saved composition and order; and observation lists materialised every retained row. Switching, composition and paging all work as labelled now, and search no longer recomputes totals.

- **Log now uses the reader's per-card History page size.** Sessions and trips start from the
  stored `history_page_sizes` value for their composed card instead of a fixed eight rows, and a
  changed setting is reread on the next projection or Log opening.

- **A background vehicle refresh now shows the Log loading state.** The page follows the shell's
  refresh request and projection phase, clears the spinner on success, failure or cancellation,
  and keeps the stale and activity filters unchanged.

- **The copied Log summary and period report now use the reader's language, and mixed-currency report rows keep their own currency.** The All-history summary no longer falls through the date-range path, the report labels come from the shipped resources in all 15 locales, and the report data set writes each row's actual currency instead of the configured one.

- **Session and trip row buttons now have composed accessible names.** Each name identifies the
  row by date and its displayed figures without adding a VIN, location or other private field.

- **Windows Log keeps hidden trips and purposes across restarts.** Hiding or restoring a trip and
  choosing a purpose now append the correct durable history kinds, and the Log page reloads the
  newest choice for the selected car instead of forgetting it when the page is rebuilt.

- **Accept the macOS language names and pressure spellings when importing settings.** `swedish`, `chinese`, `kilopascals` and `bars` normalize to the same stored values the Windows settings use, while BCP-47 tags still round-trip.

- **Sign in to NexBlue with the account-type enum the live API expects.** The login body now sends the integer value instead of a string.

- **Read NexBlue command results from `result`, persist every rotated refresh token before use, and stop signing in again just to list chargers.** Covered by the focused regression tests and review.

- **Notification tap targets expire instead of accumulating for the life of the app.** Activations for posted banners were kept until tapped, so dismissed banners grew memory without bound in the tray process; they now expire after seven days with a hard cap, and deferred recurring-report markers are likewise bounded.

- **Ship the notification body copy in the app resources.** Charging, software, service, charger, climate and planner banners no longer depend on a hard-coded English fallback.

- **A restart can no longer send the same once-per-day notification twice.** Daily claims are
  stored in a notification SQLite ledger keyed by the local day, kind and an opaque car reference,
  so the row contains no VIN, address or token.

- **The notification master switch now disables every per-event toggle and clears the badge.** The
  stale "takes effect on next start" note is gone from private details; notification changes apply
  to the next banner because the publisher rebuilds its policy on every publish.

- **Notification Settings now reports the Windows permission state and can request access again.** Registration
  failure is shown in packaged and unpackaged builds; the request path registers again and opens the
  system notification page when Windows still blocks banners.

- **A portable launch no longer warns that notifications failed to register.** An unpackaged process has no application identity for the notification COM server, so Settings reports notifications as unavailable once without writing a warning on every launch.

- **Private notification details now replace the whole banner body with a generic sentence.** Masking
  a VIN, location or token inside an otherwise detailed body was not enough; the body is now
  "Open Hisingen for details." whenever the reader asked for private details.

- **Give every visible notification switch a real producer and wire the missing thresholds.** Plug-in, software, openings, service, slow charging, rain, evening-unlocked, charger, climate and warning notices now fire under the same master consent, and tomorrow-prices fires once per local day.

- **The Vehicle Data Notifications switch now actually gates notifications.** Publishing checked only the master switch and per-event toggles, so turning the feature off changed nothing — including a tray outcome banner that bypassed the publisher entirely; the effective gate now folds the feature into every path (the explicit test notification from Settings still works as a diagnostic).

- **Offer Now quick commands when the car has not reported a state, send every supported climate parameter, and derive charge target/current ranges from the vehicle profile.** The conservative 40–100% and 6–32 A fallback still applies before discovery.

- **Readiness and weather now follow the saved Windows Now card order.** Both mount through the
  same composition path as the other Now cards, so reordering or hiding them in Settings moves
  them instead of leaving them in fixed rows.

- **Now no longer aborts its projection while rebuilding the detail-card layout.** The receipts slot now moves its container instead of a nested card, and the layout rebuild deduplicates and reattaches children in one pass. Controls, readings, Plan, Log and Car receive their updates again.

- **An unknown lock state now draws its own lock glyph on Windows Now.** The card no longer keeps
  the previous locked or unlocked icon when the car stops reporting the state.

- **Windows Now reports offline, cached and stale readings before asking for sign-in.** A hidden
  card no longer makes the remaining readings look incomplete, because the saved composition
  decides which cards count toward "Some readings are missing".

- **Doors, openings and tyres now report partial data honestly and the tyres card ships by default.** Unknown panels were stripped before summarising, so the card claimed "all closed & locked" over a reported subset, and the tyres card was unreachable unless hand-added to the layout; verdicts now distinguish reported, partial and not-reported, and tyres joins the default layout unless deliberately hidden.

- **Let each idle/overstay fee rule keep its own currency.** The editor fills the configured electricity currency but saves the value the reader wrote with the rule, so a mixed-currency rule set is not relabelled.

- **Match the Mac panel defaults and add a Reset panel sizes action.** A fresh install keeps the panel open when focus moves and leaves the floating charging panel off; reset restores the standard size, density and dimensions.

- **Opening the main panel no longer freezes or crashes on the All-history view.** Battery-chart date padding overflowed the representable range for All-history (and tiny chart widths inverted label clamps into a native fail-fast), while every snapshot synchronously rebuilt all pages on the UI thread; ranges now saturate, tiny plots skip safely, and Car/Plan/Log projections drain at low priority coalesced to the latest snapshot.

- **The final review found three user-visible gaps in the completed wave.** The Log consumption card could appear twice in the Driving and Energy & Fuel groups, a composed Plan-control card could start with the full Plan page heading and loading notice, and the Polestar connection-mode selector saved an account-scoped value that composition never read. The card is now registered once, composed cards hide the page-level heading and fallback states, and the selector writes the global mode that the provider actually uses.

- **Plan's charging and planner cards no longer vanish when permission is off.** The cards stay
  with the readings the car already reported and disable their controls with a visible reason;
  only the reader's composition switch takes a card off the page.

- **Windows Plan keeps the car's advertised charging limits when the command profile expires.** The
  target and current sliders stay visible as read-only last-known controls instead of snapping back
  to 40–100 % and 6–32 A, and each write follows the profile's advertised flag.

- **Windows Plan now follows the Controls composition and the reader's permissions.** Climate
  leaves the page when its card or Remote Climate is switched off, the charging card follows the
  charging and schedule permissions, saved charge locations follow their own permission, the
  planner obeys Smart Charging Planner, and Schedule Details stays available without a command
  host because it only reads. Planner Settings and Charging Alerts links open the matching
  Settings destinations.

- **Plan had no page heading and its disabled "Add this place" button explained itself only in the accessibility help.** Plan now opens under a Plan heading, and the saved-locations note gives the same visible reason for a disabled add action, including a vehicle that has no create operation.

- **Windows routines match the macOS step catalogue.** Charge-target choices carry explicit
  50–100 % values, engine steps expose their run time, locally stored routines stay editable when
  the profile is stale, and an interactive run lets the command router ask for owner verification on
  unlock, window, tailgate and engine steps without blocking the UI thread.

- **Windows Plan reaches saved charge locations and explains each field it cannot change.** The six
  location commands follow the charging profile, per-field buttons name their disabled reason,
  minimum charge and identifiers are validated before a send, saved coordinates are shown when the
  car reports them, and tray and shell routing uses Remote Charging like Plan.

- **Windows schedule authoring follows the car's write flags.** Only supported kinds are offered,
  an existing schedule keeps its kind, queued C3/gRPC timer writes stay visible until the car
  reports them, and daylight-saving validation checks the schedule's next actual occurrence.

- **Windows Plan now says what happened to a schedule change.** Location aliases are replaced
  under privacy redaction, a zero-length charging window is refused, local save and delete
  failures are shown instead of reading as success, a change in flight disables its row, and a
  sending note turns into the delivered or refused outcome the authority reported.

- **Planner statuses now name the real reason there is no window.** "Prices unavailable" was shown when the planner was simply not configured, the battery was already at target, charging details were off, or Home Assistant owned the plan, and tomorrow's publication time was hard-coded; each state now has its own message on Now and Plan, committed windows are shown instead of re-planned, and price-source fallback is visible in summary.

- **Charging planner passes can no longer overlap each other.** The re-entry guard was only set after the first network call, so a timer tick or refresh arriving mid-pass could run a second pass against the same planner state; the guard is now claimed atomically before any await and the shared planner state is thread-safe.

- **Polestar C3 reads now retry once after a refused bearer.** A 401 or 403 from a car-service
  read renews only the read grant and replays the detail reads with the replacement token; the
  read-host discovery can also fall back to the command grant, matching the command-profile
  ladder. A second refusal is reported instead of being treated as an empty reading.

- **Complete Polestar sign-in and Data Portal reads against the live service.** A trusted HTTPS upgrade now handles the identity hop, and the M2M grant accepts the camelCase token response the portal actually returns.

- **Read Polestar Data Portal charge settings from the `/charging/` endpoints, and keep successful battery, odometer, climate and location readings when one optional domain fails.** Covered by the focused regression tests and review.

- **The Polestar Data Portal call budget now survives a restart.** The daily counter is stored
  as a non-transferable preference, restored when the provider is built, and saved whenever a
  portal read reserves a call or the service returns Retry-After. A settings archive never
  carries the counter.

- **Polestar renders and the car gallery work without local configuration again.** The public
  vehicle-image key ships as the fallback after the environment variable and build metadata, so a
  fresh install can fetch studio images while account and portal credentials remain separate.

- **Keep battery and odometer readings when one Data Portal domain refuses access.** A per-endpoint 403 marks that domain failed instead of discarding the whole refresh.

- **Keep a separate price alert level for each currency.** A euro spot price is compared with the level entered for euros instead of the SEK level.

- **Show and produce the electricity price alert only in automatic-price mode.** A fixed or night tariff no longer exposes a threshold that could never move.

- **Windows Polestar C3 reads now keep the battery, climate, tailgate and health fields they dropped.** Range in miles, consumption and energy use, discharge limits, preconditioning, seat
  heating and ventilation, the tailgate's own lock, the 12 V warning and the nested lamp block all
  decode into named readings instead of disappearing.

- **Windows Polestar Data Portal calls now follow the enabled features and the remaining daily quota.** A refresh requests only domains an enabled feature uses and spreads the remaining
  10,000 calls across the refreshes left in the UTC day, so optional domains thin out instead of
  going dark at the hard limit. The counter can be exported and restored so a restart does not
  reset the day's spend.

- **Windows Polestar reads now treat a 403 like a refused session instead of a fatal answer.** A
  forbidden telemetry or discovery response renews the read grant once and replays the request,
  and a second refusal reports the real HTTP status instead of hiding the session problem.

- **Windows Polestar refreshes now read health once and request software in the reader's locale.** Tyre, service and lamp detail all come from the single GetHealth reply, and GetSoftwareInfo carries the current locale with the Scheduler's schedule, relative time, setter and software id merged into the result.

- **Windows Volvo optional endpoints now have their own refresh window and stand down when restricted.** Tyres and diagnostics refresh every five minutes, statistics, brakes and location
  every fifteen, and energy capabilities hourly; a 403 or 404 is not re-probed for an hour.
  Location is only requested when the recorded grant includes `location:read`.

- **Windows Volvo cars now keep the preferred workshop the diagnostics endpoint reports.** The workshop name and id decode beside the service countdown and reach the Car service rows; an absent or literal "null" field stays unknown.

- **The Windows provider wave closes the Polestar portal, C3 cache, Home Assistant, NexBlue, Tibber, Perific and solar gaps.** Portal decoding now has a golden fixture snapshot covering nested target SOC, flat health, exterior, availability, climate, pre-cleaning, location, charge locations, timers and energy fields. C3 optional reads use 5/30/90-minute TTLs, single-flight coalescing, an empty/refusal stand-down and documented endpoint fallbacks. Home Assistant writes current limits and imports captured sessions; NexBlue writes timers, preserves repeat days and attaches hourly measurement profiles; Tibber reads consumption/production totals and the live subscription; Perific restores at startup and exposes live load; solar selection can use a saved charge location and advises on surplus. Provider fixtures and the opt-in live probes pass.

- **Windows shows every open command receipt and acts on the one chosen.** Retry, authorize, undo
  and dismiss now target their own receipt instead of the newest one, and the outcome notice clears
  after 45 seconds.

- **One receipt row from a newer build no longer empties the whole command audit.** Reading the ledger parsed each stored command case with a throwing parse, so a single unknown case name discarded every valid receipt; unknown rows are now skipped and valid rows still return.

- **An awake car keeps its normal cadence while it is still reporting.** The stretch to the long
  idle interval now requires both the availability frame and the newest battery or charging
  report to be stale.

- **Make the Settings Remote Command Permissions destination real, reachable from search and from the Remote Controls button.** Covered by the focused regression tests and review.

- **Start a fresh installation with every remote command family switched off.** Enabling remote controls no longer opts into locks, climate, charging, windows or software implicitly; the reader enables each family explicitly.

- **Session, settings and backup exports now run the privacy audit before writing.** A raw VIN,
  an unconsented coordinate or a token-shaped value blocks the document, the settings import
  rejects nested credential material, and a macOS backup that declares provenance is validated
  whole before any history row is written.

- **Refresh-token rotation now has a generation and a cross-process lock.** One named mutex owns
  a token while it rotates, the lifecycle reloads the persisted rotation under that lock, and a
  refresh token that was already rotated is refused as a replay instead of being spent again.

- **Charging sessions without a stored energy total now show their sample-integrated estimate, labelled as estimated.** Sessions parsed with null energy rendered only dashes and dragged headline totals to Unavailable despite power samples existing; integration now mirrors the recorder's gap/pause rules and is attributed as estimated everywhere it is summed, never as metered.

- **Record the charging price, tariff and currency context with a session, and normalise currency codes before comparing or totalling costs.** Covered by the focused regression tests and review.

- **The Settings page no longer fails to construct on every launch.** The account section now initializes its quota label before the first refresh reads it, so the gear remains available and every Settings destination can open.

- **Windows Settings imports macOS property-list archives and applies transfers immediately.** The
  Backup destination accepts the XML property list a Mac exports as well as Windows JSON, rejects
  binary lists and credentials with a clear message, and re-projects the shell after import or
  reset.

- **Settings repeated the hotkey example under all seven shortcut rows and left an unpackaged build's automatic update checks looking live.** The example is stated once in the section note, the "Where secrets are stored" explanation spans the row instead of being pushed aside, and a build without an update channel disables the automatic check controls and says why.

- **Windows language application and Settings notes no longer carry stale copies.** The app now applies the stored interface language through Platform/AppLanguage, retention and private-detail notes say the change applies immediately, and the fuel/energy unit rows no longer claim Windows does not convert them.

- **Windows Settings strings now ship in every locale.** The generated resource files carry the
  Settings keys used by the destinations, sections and account forms, so English fallbacks no longer
  replace the translated resource in all fifteen locales.

- **Windows Settings search now covers every script, section titles and an All destination.** A
  Korean, Chinese or other non-Latin label stays searchable, a section name finds its destinations,
  and signed-out accounts hide the destinations that need a connected car.

- **Refuse UUID-shaped secrets inside transferred settings data.** Only identifier fields are masked, so a token hidden under any other field still stops the export.

- **Import macOS settings property lists and export a reciprocal plist the Mac app can read.** Theme, tab-layout and overstay data payloads are decoded, malformed payloads skip with a note, and the JSON export remains available for Windows-to-Windows transfer.

- **A deep link that arrives while Hisingen is still starting is no longer dropped.** When
  startup outlasts the wait, the link is now handled once startup completes (identical links
  share one continuation) instead of showing a failure at once.

- **Staleness is now judged by when the car reported, not when the app fetched.** A just-fetched six-hour-old report previously passed every freshness gate (commands offered, "live" charging motion, compact/floating panels showing live); missing report times now fail safe to stale, consistently across the page, readiness checks, compact panel and tray finish times.

- **Launching Hisingen again now shows the signed-in shell instead of the welcome page.** A cold launch could stay hidden in the tray, a second launch during startup lost its show request, and re-activation froze on onboarding because accounts were not restored yet when the window was created; every activation path now waits for startup and routes destination-less opens to the shell.

- **Startup diagnostics keep their stage name and exception type.** The redactor now treats those as labels while still removing paths, VINs and credential values, and COM failures also record their HRESULT, so a support log identifies the failing surface.

- **Windows draws the tab bar and each page's cards from the saved composition.** Hidden tabs leave
  the bar, the reader's order is kept, a custom tab composes its chosen cards, and the Plan, Log and
  Car pages hide the cards that were switched off.

- **The custom title bar no longer throws while recalculating the non-client inset.** A window state can report a negative right inset; the header now clamps it before constructing the caption column, so resizing or restoring the window cannot fail the layout pass.

- **The tray's Start climate row now uses the saved cabin temperature.** It sends the same
  preference the Now and Plan controls use instead of an unstated default, and the gate sees the
  same parameter set as those surfaces.

- **Show only tray label styles that the Windows tray actually renders distinctly.** Battery, battery and range, range and icon-only remain; the four duplicate styles are no longer offered.

- **The non-activating charging panel can now be dismissed from the keyboard.** Escape is
  registered as a hotkey only while the panel is shown and the pointer is over it, so
  WS_EX_NOACTIVATE stays in place without trapping the reader, and the panel shows cost and a
  reported charging ceiling when the composition supplies them.

- **Tinted tray icons are now reused instead of being recreated on every tint change.** Each
  glyph, colour and taskbar-theme combination is created once and kept for the life of the
  tray icon, and the cached handles are destroyed only when the tray icon is disposed.

- **Onboarding no longer records completion before account discovery answers.** The write waits
  for a connected projection, while the welcome page's Authorize commands control now uses the
  same remote-authorization path as the setup pass.

- **Tray tinting now calls the Unicode GDI `GetObjectW` entry point.** The missing `GetObject` export made every tint attempt fall back to the plain glyph; the tinted icon now builds normally.

- **Correct trip segmentation so a whole-kilometre odometer and a finer trip meter no longer double-count distance, and long movement gaps are reconciled.** Covered by the focused regression tests and review.

- **Export reports and handover PDFs with the original Unicode text, including Nordic letters, `€`, `°C` and CJK, and never put a VIN in the suggested filename.** Covered by the focused regression tests and review.

- **Show every Windows reading in the chosen units.** Weather wind, trip speed, tyre pressure, fuel price, range, chart axes, seasonal temperatures, battery-trend and cost captions and period reports now follow the saved distance, pressure, fuel and temperature preferences, and notification and report figures—including service-due distance—use the reader's locale while CSV stays invariant.

- **Offer hourly, six-hour and monthly update checks and keep the Updates page reachable while automatic checks are off.** The stored interval now round-trips through the same allowlist the checker uses.

- **A failed Windows update is now retryable and reports its phase.** Check and install run
  through the shared `WindowsUpdateChannel` state machine, expose progress and the last redacted
  error, and keep a refused download or install in `Failed` so the next attempt can resume
  instead of dead-ending. Automatic checks respect the stored interval and never start a second
  download while one is installing.

- **Volvo now keeps read scope evidence, protects the command identity, and restores its transport behaviour.** Read sign-ins persist requested/granted scopes, tier and grant time, refuse a different authenticated subject when a command identity already exists, keep the command grant across read sign-ins, cache the advertised command list for fifteen minutes with stale fallback, read the PHEV subscription on its own one-hour TTL, preserve 422 detail, map Accepted/Delivered/Completed stages, and expose upholstery, gross weight, seat/door counts and both provider images.

- **Keep the separately authorized Volvo command grant when an ordinary read sign-in is repeated.** Covered by the focused regression tests and review.

- **Volvo unlock acknowledgements no longer read as an unknown outcome.** A `readyToUnlock` reply is recorded as a delivered timed unlock, and a returned `failureReason` is kept as a safe rejection detail instead of being flattened to a generic refusal.

- **Volvo sign-in now completes in unpackaged builds.** The callback returned through the custom app scheme that unpackaged builds cannot receive, and first-time sign-in refused because no client credentials were provisioned; Volvo now uses the embedded browser that intercepts the hosted redirect, and build-time client registration mirrors the macOS model (stored credentials still win).

- **Show warnings as one episode from first seen to cleared or still open.** A repeated refresh no longer duplicates a warning, a pre-period open warning remains visible, and a cleared warning closes once.

- **Window placement, tray interaction and shutdown handling are fixed.** Restored frames could land completely off-screen (and minimized/maximized geometry poisoned the saved frame), tray double-clicks toggled twice into a no-op, compact-tab underlines desynced from content, tab labels never appeared at any width, and Windows shutdown hid the app to the tray instead of quitting; frames now clamp to the saved monitor's work area at its DPI, saves skip sentinel geometry, and session-end quits cleanly.

- **Openings and tyre status text on Now is visible again.** Assigning a null foreground in
  code rendered those verdicts and pill statuses transparent in WinUI 3 even though the text
  was present; the warning colour is now applied only in the warning state, so the styled
  ink colour shows otherwise.

- **Plan preset radios no longer crash the app on refresh.** Reusing a checked preset
  RadioButton across redraws could unregister it from its WinUI group twice (a double-free);
  the Plan page now rebuilds its preset radios instead of reusing them, and the compact
  panel guards its own IsChecked writes the same way.

- **Restoring an oversized database backup is now refused before it is opened.** The picked
  archive, its manifest and each database inside it have size limits aligned with the existing
  backup caps, so a small file that expands to an enormous archive can no longer fill the
  restore staging folder; a legitimate backup written by the app is unaffected.

- **The openings schematic's hood and tailgate outlines overshot the car body.** macOS's hand-drawn Polestar 2 contours protruded past the nose slope, the rear bodywork and over the rear wheel, which only shows in Windows because every reported panel is outlined there; the hood, tailgate and sunroof contours now follow the drawn silhouette, while doors, windows and wheels keep the macOS geometry.

- **Cancelling the embedded sign-in window no longer shows as a failure.** Closing or cancelling
  the in-app sign-in window (or choosing no car afterwards) now returns to the sign-in page with
  the brand and account choices kept and Connect enabled again, instead of showing "Sign-in
  failed. Try again." with Connect greyed out until Retry; genuine sign-in refusals still show
  the failure banner and Retry.

- **Rapid sign-in retries no longer collide with the previous attempt.** A new embedded sign-in
  window now waits bounded for the previous window's profile erase to finish instead of falling
  back to the system browser while the old browser process was still exiting, and a callback from
  a superseded window or flow is drained as stale instead of failing the fresh attempt.

- **Volvo sign-out no longer waits on token revocation, and three payload gaps are closed.** Sign-out
  purges the local grants first and revokes the captured Volvo ID refresh tokens in the
  background within five seconds, matching macOS; the premium subscription read also accepts
  macOS's nested `vocSubscription` shape, an `expired_token` refresh refusal now purges a
  dead read grant like `invalid_grant`, and the command list also accepts a bare root array
  instead of only the `data` envelope.

- **The Windows sign-in credential fields are localized.** The Volvo client ID, secret and VCC
  key fields now resolve through proper string resources in all 15 locales (English fallback
  where translations are pending), and the localization literal audit passes clean again.

- **A dead Volvo or Polestar grant is now matched on the OAuth error field and reported by code only.** The Volvo refresh purge no longer treats a dead-grant code mentioned anywhere in the response body as fatal, matching the field-exact macOS classification, and both providers now report a purged grant with its validated OAuth error code and nothing from the response body or the stored token.

- **The P0 parity gate now finds its Persistence test host on a clean checkout.** The solution
  build emits that test project to `bin/Release`, while `dotnet test -p:Platform=x64
  --no-build` starts the x64 apphost under `bin/x64/Release`; the gate now builds that
  project directly when the apphost is absent and names the expected path if it is
  still missing.

- **Diagnostic logs now mask bare token-shaped values.** A long unkeyed value carrying both
  letters and digits is replaced with `<redacted>` when a log line is written and again when a
  diagnostics bundle is exported, while long letter-only identifiers, exception type names and
  pure numbers stay readable. Resetting transferable settings, or erasing one vehicle's
  settings, now also deletes the crash dumps beside the logs; the log files themselves are
  still removed only by the full erase.

- **Now's control cards could stay blank after a tab switch, the compact panel's last row was clipped under its Open bar, and the panel used far more CPU than the main window while open.** The card entrance fade held its end value only in the storyboard, so stopping it on unload left the local opacity at zero and the cards invisible until some paths repainted them; the panel's scroll content had no bottom inset, so its last row ended flush under the foot bar; and the panel re-rendered and rebuilt its tab stacks on every projection, even while hidden. The entrance now commits its resting opacity and restores it on unload, the scroll content carries a density-matched bottom inset, and the panel writes only changed values, updates just the freshness line on its age tick, and defers rendering while hidden.

- **Settings, notices and tabs no longer contradict each other.** Diagnostics now derives a
  provider's connected state from the same account health as the Accounts banner, the
  "Reading is out of date" notice ages with each new projection instead of freezing, a
  programmatic (UI Automation) tab selection activates the tab and dismisses Settings
  like a click, and the compact panel root announces the tab it is showing.

- **The tailgate outline in the Doors & openings diagram no longer touches the rear lamp.** The
  refitted Polestar 2 tailgate point still landed on the lamp's outer edge in the drawn
  silhouette; the tip and its lower curve now sit inside the bodywork, clear of the lamp.

- **The main tab strip now renders reliably in unpackaged builds.** The tab items' style target
  now matches the derived item type, and a defensive guard logs and continues instead of aborting
  tab creation if style application ever fails.

- **Returning to Now no longer shows blank battery and range figures, and the Log battery chart's hover readout no longer repeats the same entry.** Switching back from Log or Settings only swapped the page in without re-presenting the latest readings, so a snapshot applied before the page was composed (or while it was swapped out) could leave the hero figures and controls missing until the next refresh; the shell now re-presents the stored snapshot on return to Now. On the Log battery chart, duplicate readings at the hovered point collapsed to one entry per series, and a range inside a single day labels its time axis by time of day instead of repeating the same date.

- **The Car page no longer grows memory on every visit, tab switches no longer rebuild it from scratch, and the open compact panel no longer re-renders unchanged figures.** The vehicle hero was re-decoded at full resolution and the model outlines re-parsed on every visit; both are now decoded once at display size, cached within a hard bound, and reused across visits. Car rebuilds queued while the page is off-screen stay pending and run once when it returns, instead of rebuilding on every background refresh and again at the switch. The compact panel now coalesces each refresh burst into a single render and skips it entirely when every figure it draws is unchanged, so an idle open panel sits quiescent while live charging still updates at the usual cadence.

- **Degraded Volvo readings now show their labels in the selected language.** The labels for a
  reading the car service answered without a value (battery charge level, charge target, charging
  power, odometer, speed and the rest) were always shown in English; the rows now resolve through
  the same resource entries as their healthy counterparts, the fuel-level label gained its missing
  resource entry, and the literal audit recognizes the label table, the compact panel's render
  signatures and the startup milestone stages as the non-copy or keyed strings they are.

- **The car outline no longer floods the log with a warning on every redraw.** The cached outline geometries were shared between drawings, but a WinUI geometry can belong to only one shape, so every drawing after the first threw and logged; the outline cache now keeps the parsed path markup and creates a fresh geometry for each drawing, and a genuinely unreadable outline is logged once per car instead of once per draw.

- **Idle Windows CPU no longer re-renders every surface for each refresh enrich.** A refresh
  used to project and present six times per cycle and rebuild the Plan page once per value a
  drain applied, so a settled window spent seconds of UI-thread time every live cycle; enrich
  results and Plan values now coalesce into one present and one Plan refresh per turn, drawing
  the same latest state.

- **The Windows app no longer burns CPU or memory while idle.** Every preference read opened a
  fresh database connection and the projection reads preferences hundreds of times per refresh,
  so at the 30-second live cadence roughly two seconds of processor time per minute went to
  re-reading unchanged settings; preference values are now cached in memory (validated against
  the database file, and coherent across store instances). The Car page also rebuilt all of its
  sections, diagrams and hero image on every projection even when nothing on it had changed,
  stepping memory up by over 100 MB per minute of dwell, and the Log page recomputed its history
  several times per drain for the same unchanged data; both now skip the rebuild when their
  inputs fingerprint identically to the last drawn state.

- **Retry the sign-in method that failed.** First-run errors appear beside the attempted method. Settings removes repeated disconnected notices and Volvo flags an invalid VIN while you edit.

- **Log filters stay reachable in narrow panels.** More lists the available choices when they cannot fit on one row. Charging sessions replace empty driving totals in the overview.

- **Period comparisons identify each value for screen readers.** Date fields and report cells include their period number and metric.

- **Compare ownership costs per 100 km or 100 mi.** Reports use charger readings when available and keep unpriced or incompatible charges out of the known subtotal.

- **Comparison date fields follow the selected preset.** Choosing Same dates or Earlier period updates both displayed dates to match the report.

- **Daily summaries check range and battery freshness separately.** A recent battery reading no longer makes an old range look current. Missing warning coverage is marked as unreported.

- **Read the correct electricity rate and solar forecast across each bar.** Chart selections respect gaps and accessible labels use the full interval.

- **Find charger-only sessions by measured energy.** Log search prepares text once per index and clears the active search when switching vehicles.

- **Maintenance reports failed deletions.** The log refreshes only after the selected record is removed from the current vehicle.

- **Measurement units follow distance preferences until you choose an override.** Opening Settings no longer saves the displayed defaults. Reset the Units section to remove your overrides.

- **Keep cached readings separate during a live refresh.** Plan identifies missing values and ignores invalid battery or target percentages when checking departure readiness.

- **Explain when EcoPilot controls charging.** The NexBlue timer identifies EcoPilot and leaves its schedule untouched. Unsupported configurations no longer show an incorrect country restriction.

- **Recurring reports count charging costs once.** The summary keeps estimated trip costs separate from charging expenses and identifies energy delivered by charging sessions.

- **Period reports follow screenshot privacy while open.** Comparisons update vehicle labels immediately. Copy and Export mask the VIN and omit vehicle names and maintenance titles, including when privacy is enabled while choosing a file.

- **Plan uses reported charging durations.** An unknown end time no longer adds an hour of charging. Overnight windows follow the local clock when daylight saving changes.

- **Verify both Polestar restore paths in the read-only live test.** Check that a fresh session reuses its grant and that recovery from a refresh token needs exactly one new grant.

- **Report values are grouped by metric for assistive technology.** The comparison keeps each pair of periods together so readers can navigate directly between figures.

- **Reports include sessions right up to midnight.** Date filters now run before the record limit. You can also add expenses in an empty period.

- **Reports distinguish missing trips from zero distance.** The card, comparison and exported text agree when no trips are recorded. The export no longer describes every cost as an electricity rate estimate.

- **Charging notes keep their drafts when switching sessions.** Retry failed saves in Log. Screenshot privacy hides notes and named locations in the session list and curve.

- **Compact Settings keeps every section within reach.** Use More to change sections. Longer shortcut names wrap, and choosing the current section clears an active search.

- **Translate shared settings rows.** The localization check now covers unit headings and notification, vehicle data and remote control rows.

- **Keep the saved solar array size when an edit is invalid.** Return or leaving the field saves the completed value, including fractional sizes. Clearing the field turns off panel estimates.

- **Signing out or switching accounts could affect the wrong account.** Signing out with a second
  account of the same brand could remove or block the account that remained, signing in to a second
  brand could overwrite the first one's record, and removing an inactive account changed the active
  one. A switch now stops and keeps the current account when the Keychain refuses a change.

- **Vehicle artwork can reload immediately after an erase.** A previous request can no longer discard the new image.

- **Audit remediation across macOS, Windows, Home Assistant, and CI.** Fixed Windows headless CLI Windows Hello bypass, forced confirmation on Windows `hisingen://` command deep links, non-Swedish Tibber SEK spot backfill, `GridTariff` `capacityPeak` persistence on decode, lifetime cost-per-mile conversion, `HomeAssistantSocket.stateChanges()` timeout and cancellation, Home Assistant planner deadline cap and $O(N \log N)$ window search, active-plan flash-wear fingerprinting, `DiagnosticLogExporter` `Authorization: Basic` and `lastDisconnectReason` redaction, WAL-read single-pass JSON backup with session/tag/metric fields, Command Palette accessibility and capability gating, Large widget fallback notice, CLI `unknownOutcome` exit-code parity, and CI/documentation hygiene.

- **Command history now reports missing audit records.** Confirmation and timeout handlers log failed updates without exposing vehicle details.

- **.NET builds release the build lane when they finish.** MSBuild and compiler servers no longer stay behind holding its lock. `Scripts/test.sh` also removes the preference files its own run created, which had been accumulating in `~/Library/Preferences`.

- **Charging imports could stop with no warning.** When NexBlue, Easee or Zaptec refuses the saved
  login, Hisingen now sends a notification asking you to sign in again and records it in the log.

- **Switching chargers keeps each plan with its charger.** A delayed cancellation can no longer end the newly selected plan.

- **Plan previews leave the active charger alone.** Home Assistant keeps its existing mapping and listeners during a preview or a rejected submission.

- **Large retry intervals no longer crash charger logging.** Hisingen omits the interval when it cannot represent the number of seconds.

- **The current selector follows the charger’s supported increments.** Hisingen hides the control when the charger accepts no whole-amp setting between 6 and 32 A.

- **Labels no longer overlap in the Log's charts.** Units sit clear of the top axis value, and
  23:00 in Driving Patterns is no longer cut off. In the charging curve, the target and averages
  are named above each chart instead of on top of the lines, the voltage values are readable, and
  the price line stops at the edge of the chart when the car stayed plugged in after charging.
  Plugged In shares the row with the other figures when it fits. A trip of 20 km or more averaging
  under 10 km/h shows no average speed, because its duration includes time parked.

- **Monthly charts name each month once.** A chart with two or three months repeated their names.

- **The macOS CI jobs pass their architecture check again.** The setup step used a variable name that GitHub reserves, so every build leg compared the wrong value and stopped.

- **Releases wait for the check that CI actually reports.** The release proof and the CI contract checks now expect the cross-built Intel leg, and the Polestar decode check reads the split gRPC sources.

- **The advisory CodeQL workflow finishes again.** The instrumented Swift build now overran
  its 60-minute step timeout after the December merges; the build step has 75 minutes and
  the job 120.

- **Consumption Trend draws its average separately.** The readings and the 5-point average were joined
  into one line, which ran back across the whole chart.

- **Keychain failures no longer lose or hide a login.** A mistyped Easee or Zaptec password no longer
  replaces a working one, a damaged data-portal item can be replaced or removed, a renewed token that
  could not be saved is saved again, and a credential that could not be deleted is reported. The app
  and the command line no longer overwrite each other's changes.

- **The detached dashboard window stopped updating and kept running after it was closed.** It now
  updates while the menu bar panel is closed, and closing it stops its timers and frees its views.
  It reopens at the same place and size.

- **Erasing a vehicle now also drops its decoded artwork.** The erase sequence cleared the raw image bytes but left the decoded renders resident in memory for the rest of the session, so a signed-out vehicle's pictures stayed available to the next reader until relaunch.

- **Erasing all vehicles now removes local recovery copies.** Hisingen keeps your exported files and reports a failure if it cannot clear a recovery copy.

- **Five changelog entries now pass the format check.** Each explanation starts on the same line as the bold summary.

- **Charging plans wait for confirmation.** Home Assistant retries a missed stop at the target and marks the plan complete when the charger reports it has stopped.

- **Price changes no longer interrupt a charging window.** Home Assistant remembers when the current window ends, even after a restart.

- **Stale charger readings no longer trigger a stop.** Home Assistant waits for fresh status before sending the stop command at the charging target.

- **A silent home charging server could block its connection attempt forever.** Home Assistant and
  Tibber connections give up after a fixed time, but the wait for the server's first message
  ignored that limit. The connection is now closed when the time is up, so the app can retry.

- **Tibber and carbon readings return after sleep.** Hisingen restarts those polls when the Mac wakes. Home Assistant users without administrator rights get live charger updates again, charging sessions recorded before the Hisingen component was installed appear again, and a failed ENTSO-E refresh keeps the published prices that still cover the current hour.

- **Vehicle image actions report failures.** Copy and full-size previews show errors, and each preview opens a separate temporary file.

- **Intel tests run under Rosetta on Apple Silicon CI hosts.** SwiftPM uses an Intel process for test discovery and execution so it can load the test bundle.

- **The legacy password migration now uses the injected keychain.** It previously read and wrote the static app keychain regardless of the store the preferences were built with, which bypassed the test seam and could touch the real login keychain from a scoped store.

- **Lifetime charging cost compares the same dates.** The cost per kilometre or mile divided up to two years of charging by only the distance still in detailed history, which could overstate it several times over. Energy, fuel and distance now cover the same period.

- **The Log reloaded on every reading while a car was charging.** Every reload ran all of its
  queries and closed any trip you had opened. New readings now reload it at most every 30 seconds,
  and open trips stay open.

- **Log and Settings do less work while you scroll.** The Period Report stays on screen instead
  of reloading each time its card scrolls back into view, and the check for charging sessions
  without a price no longer runs on every pass. Settings reads car images and saved charger and
  meter account names in the background.

- **Logged trips keep the temperature they were driven in.** Consumption against temperature had no
  data without it, because only logged trips carry their own consumption.

- **Hisingen could stop responding while the database was busy.** Saving a charging baseline or a
  command receipt waited for backups and compaction to finish. These writes now run in the
  background. Databases over 128 MB are checked for damage after launch, so they open faster.

- **Unknown door readings no longer appear closed.** VoiceOver names each reported side and distinguishes ajar from open.

- **The diagram highlights the reported open door, window or flap.** Use the context menu or VoiceOver actions to select either side.

- **A home charge was left unassigned whenever another car charged at the same time.** The paired car
  now gets the session when it started within 30 minutes of the charger and every other car's start
  is at least 30 minutes further off. Sessions already left unassigned move when they are imported again.

- **Charging and history work now stops when asked, and live-stream handshakes cannot hang.** Home Assistant and Tibber connections time out when the server never answers, history loads
  abandon stale work instead of queueing behind it, the history writer sheds derived
  observations only at an extreme backlog, and command audit writes surface failures instead
  of dropping them silently.

- **Polestar sign-in follows relative resume paths.** The .NET client resolves paths against the sign-in server and checks the resulting address before continuing.

- **An expired Polestar Developer Portal client kept retrying with no useful message.** Hisingen now
  says the client may have expired and pauses portal reads for an hour, or until a manual refresh or
  new credentials. A missing Account ID is named too, instead of failing with a rejected request.

- **Polestar Developer Portal settings reported changes that were not there.** "Timer update queued"
  showed with nothing queued, "Last changed" never appeared for the charge target or current limit,
  and a failed cabin cleaning cycle read as perfect air. All three now follow what the portal sends.

- **Polestar Developer Portal timers showed the wrong time.** A climate timer set for 05:30 read as
  06:30 because the portal's `utc0` flag was applied on top of the car's own time zone offset, and
  a timer set on the hour lost its minutes. The offset now decides, and a missing minute is zero.

- **Menu tests now compare action names directly.** This avoids Swift compiler warnings when checking private menu actions.

- **Dates follow your Mac's region.** English on a Swedish Mac shows 21 Dec 2026, not Dec 21, 2026.

- **The request log rewrote its whole file every few seconds.** New requests are now appended to
  `api-diagnostics.journal`, and the full file is rewritten at most about once an hour or when the
  journal reaches 8 MB. Erasing the log removes both files.

- **Incomplete backups are rejected.** Hisingen checks for missing tables and columns before replacing your vehicle history.

- **A failed theme import preserves your history.** Hisingen copies themes and cached data into a temporary database before replacing the original.

- **Scheduled commands show the time you picked.** Outside UTC the time under Settings, Automations
  was shown with your time zone added, although the command ran at the right time.

- **Diagnostics exports no longer carry precise coordinates, and server-named endpoints are host-checked before tokens reach them.** Volvo location payloads are redacted at capture,
  the diagnostics archive is written with restrictive permissions, VIN path segments are
  percent-encoded, and cleartext Home Assistant addresses on the local network now warn.

- **Cheaper-charging hints return in Norway and Denmark.** A session saved in `kr` now matches the NOK or DKK prices Tibber reports for the same home.

- **Settings controls now announce themselves to VoiceOver, and global shortcuts show their Accessibility state.** Five hidden-label switches and the charging-stat reorder arrows carry
  spoken names, the stat titles localize in every language, and Settings → Hotkeys states
  whether macOS has granted the permission global shortcuts need.

- **Cancelled price updates stop processing charging sessions.** Hisingen checks for cancellation before settling prices and between writes.

- **A car could show charging power after the cable was out.** Polestar ID keeps sending the last
  charge's power, current and voltage. They are cleared once the car is unplugged or its charge has
  ended, so they no longer reach the charging card, Shortcuts or the time-to-target estimate.

- **Test runs left a preference file behind for every scratch suite.** One Mac had collected 172,000
  of them in `~/Library/Preferences`. Test suites now live in a temporary folder that is removed when
  the run ends.

- **A failed Keychain save could sign you out at the next launch.** When a renewed sign-in token
  could not be stored, for example on a full disk, the write was not tried again. It is now retried
  until it succeeds, and never replaces a newer token or one removed by signing out.

- **Trip history leaves consumption blank when only a long-term average is available.** The shared Mac and Windows test now covers a trip that switches distance counters.

- **Trips keep their previous label when a save fails.** History shows an error so you can try the change again.

- **Universal packaging.** CI now allows 60 minutes to build and validate the universal app and disk image.

- **Volvo sign-in says when your market is not supported.** Volvo's API answers that way in some
  countries, and Hisingen showed a general error before.

- **Windows screens now give screen readers a name, role and focus order for the controls that had none.** Icon-only buttons, chart plot areas, status and notice banners, the Now card grid, Car page tiles and dialog fields expose automation names and help text from localized resources instead of falling back to the control type, and decorative artwork is hidden from the accessibility tree. Source-level accessibility tests fail when a new interactive control ships without an automation name.

- **Settings and the Now page report a broken Windows sign-in accurately.** A Polestar account whose read sign-in has expired now asks to sign in again instead of reading "Connected" because remote commands are still authorized. A Volvo refusal (HTTP 401 or 403) says what to check in the Volvo developer portal, and a Volvo account that fails to restore no longer writes its message over a selected Polestar car.

- **The Windows App test lock file targets x64 again.** Its x64 section had been renamed to ARM64, so a locked restore failed before any test ran.

- **Faults in background work on Windows are now logged and shown instead of vanishing.** A shared `AsyncFaults` helper observes fire-and-forget tasks and event handlers, writes the exception to the startup log, and surfaces a readable notice when a user action such as a remote command or refresh did not finish. `docs/windows/SILENT-CATCH-AUDIT.md` lists every remaining empty catch with the reason it is safe, and the cleanup paths that swallowed real failures now log them.

- **The Car page is reachable by keyboard, explains why it has no readings, and keeps its section filters stable.** The hero is a keyboard stop with an accessible name, a signed-out or failed-to-load car shows an explanatory empty state with a Try again action instead of blank sections, the Access and Service filter buttons are labelled from localized resources, and Car exports are written to a temporary file and moved into place so a cancelled or failed save leaves the old file untouched.

- **The Car openings schematic keeps its proportions at any window size, applying a theme no longer leaves Settings, and single-day Log charts label their ticks by time of day.** The schematic's viewboxes now scale in both directions, so a card wider than the 260-wide canvas no longer fights the canvas aspect. Changing a preference such as Appearance restores the hosted Settings page if the theme re-apply swapped the surface, so Settings stays open on the chosen destination. The odometer, battery-health, tyre, air-quality, particulate, cabin-temperature and fuel charts now share the battery chart's axis labels: times (HH:mm) inside one day instead of the same date repeated, dates over longer spans.

- **One missing Home Assistant entity no longer stops a charger refresh on Windows.** Hisingen reads the remaining entities and drops the missing one's old value. Live updates also work for Home Assistant users without administrator rights.

- **Windows history editing and chart times are consistent.** Cancelling a delete returns to the editor with your changes, and chart readouts follow your 12 or 24 hour choice.

- **Windows hour labels.** Windows now shows “Cheapest hours” and hour counts in 14 more languages.

- **An idle Windows app no longer wakes the CPU for unchanged screens, and the compact panel opens faster.** Refresh work now skips the projection and present step when nothing a screen shows has changed, hidden tabs rebuild only when they are shown again, and cached preferences replace repeated store reads. The compact charging panel reuses its last rendered state on open and refreshes in place, so the first frame no longer waits for a full rebuild.

- **The Log, Plan and Settings pages validate input, draw charts with honest scales and write files safely.** The add-session dialog rejects impossible dates, energies and costs with an inline message before saving, History charts share one axis scale and legend, and daily or monthly buckets follow local days so a daylight-saving change no longer splits or merges a day. Exports and settings backups are written atomically, the Plan routine editor rejects charge targets that are not a multiple of 10 with the same message the saved routine uses, and the Settings garage, theme and diagnostics sections report failed saves and exports instead of silently doing nothing.

- **Now cards show the right state, wording and spacing.** The charging, home-charger and control cards stop showing stale or unknown readings as zero, keep their labels and detail lines in sync with the card's real state, wrap long reasons instead of clipping them, and use the planner and tariff wording from the localized resources, including the tomorrow-prices and cheapest-window notifications. The card grid keeps its order and focus when a card appears or disappears.

- **The Windows Now page says an old reading and a refused command once.** The freshness line alone marks readings as last known, a control card shows "Not sent" or "Not accepted" while the message above gives the reason, and a Volvo car is no longer told about Polestar studio images in Settings.

- **Polestar discovery tests use distinct vehicles again.** The Windows test fixtures now give each car a separate synthetic VIN so discovery can verify the full list.

- **Windows PDF tests can use macOS fonts.** Tests that require Windows Data Protection run only on Windows.

- **An idle Windows app no longer re-hashes its preferences database on every read.** The
  validated database stamp is now leased for half a second, so the hundreds of preference
  reads in each idle present reuse it instead of hashing the whole database and WAL every
  time; writes made by the app itself still take effect immediately, and a change from
  outside the app is picked up when the lease expires.

- **Idle Windows refreshes no longer re-render unchanged screens, and off-screen car diagrams and gallery tiles no longer decode needlessly.** A fingerprint of everything a projection consumes (reading values, history, fleet/features/format probes and the weather, price-slot, parking, home-charger, capability and receipt enrich outputs, plus the current minute) now skips the projection and full present when nothing changed; fetch stamps do not count as content, a new vehicle report always presents, ages still advance every minute, and any fingerprint failure or over-budget graph presents exactly as before. Showing the window again invalidates the gate. The Car page's three openings-schematic artworks now draw only when their explicitly sized box is actually arranged, so the two off-spec diagrams no longer parse their outlines on load, and gallery tiles decode only when they scroll on screen (cached surfaces are reused immediately).

- **Windows strings match the current macOS translations again.** The generated shell resources are rebuilt from the latest string tables.

- **Windows shell resources follow the current macOS translations.** The generated `Resources.resw`
  files now carry the translated action name, never-refreshed diagnostic and plan minimum instead
  of their English fallbacks, and the shell resource check passes again.

- **Windows shows honest readings at startup.** Cached readings or a loading state appear at once, "Last known readings" uses the car's report time, and stale provider data expires or retries.

- **Windows tests restore against the bumped 11.0.1 packages again.** The test projects'
  NuGet lock files now match the central package versions for Microsoft.Data.Sqlite and
  Microsoft.Extensions.Http, so the Windows locked-mode restore no longer fails with NU1004.

- **Windows themes now keep text readable in light, dark, custom and high-contrast modes.** Hard-coded colours in the Now, Car, Log, Plan and Settings views were replaced by theme brushes, high-contrast mode falls back to the system colours through a shared fallback table, and live-text values such as prices, power and state of charge use a brush that follows the active theme. In the custom theme editor the preview follows every change to the three colour boxes, and deleting a theme asks for confirmation first.

- **The Windows tray icon and Settings keep up with changes while they are open.** The tray icon is reloaded at the right size when the display scale changes, and a diagnostics update in Settings keeps keyboard focus and the typed log filter instead of moving focus to a tab.

- **Windows charts and car drawings are corrected.** Chart times use local time, the openings schematic draws the car, upright Volvos get an SUV outline, and date labels no longer repeat.

- **Render-less cars now show their outline on the Now and Car hero instead of a blank canvas, the openings schematic fills its card, compact-panel card reasons wrap to two lines, and the stale-reading banner no longer sits over sign-in.** A car with no downloaded render (for example a Volvo XC40) drew nothing because only Polestar models had a fallback outline; it now draws the outline its schematic spec selects. The schematic stretches to its card width on Now and Car, blocked compact cards show their full reason on a second line instead of ellipsizing, and only the stale-reading notice is suppressed while the sign-in surface is shown.

- **Windows speaks more plainly.** More macOS translations are reused, technical messages are rewritten, destructive actions ask first, and more controls are named for screen readers.

- **A failed Windows weather forecast is no longer requested on every refresh.** It now waits five minutes before trying again, as the price lookup does.

- **Windows windows stay where you put them.** Placement is saved and restored on screen, closing the panel no longer brings the main window back, and changing Appearance stays in Settings.

- **Theme changes.** Open views now update their colours when you choose a theme or edit its palette.

### Removed

- **Preference settings that nothing read have been removed.** The Volvo session-identity and notification-convenience descriptors, the unreachable demo-vehicle persist guard, and the never-used unconfigured Home Assistant client had no consumers; removing them keeps the settings catalog honest about what a switch or key does.

- **Remove the inert "Wide card layout" control.** It wrote a preference that no Windows surface read; the wide panel uses its own responsive card layout.

### Security

- **Expired sign-in flows are evicted, including their PKCE verifiers.** Rejected or abandoned OAuth callbacks previously retained the flow in memory past its expiry; expired flows are now pruned at sign-in start and on callback, while a live flow still survives a rejected attempt for genuine retry.

- **Signing out of Volvo now revokes the stored refresh tokens.** For Volvo ID (`vid-`) clients,
  sign-out sends a best-effort background revocation request for the read and command grants as the
  local copies are deleted, matching macOS; a failed or timed-out revocation never blocks
  sign-out, and legacy clients are unchanged because their identity system has no revocation endpoint.

- **Hisingen keeps fewer passwords and secrets.** Easee and Perific now save a token instead of your
  password, and a password saved earlier is replaced the next time it is used. Secrets read from the
  Keychain leave memory after 15 minutes or when the Mac sleeps, an account's secrets are stored in
  one place only, and an unused data-portal token is removed. Easee can end a session after a long
  time without use, and then you sign in again.

- **Credentials stay with the service they belong to.** A redirect to another host no longer receives
  a request that carries a token, key or sign-in form. Connecting to Home Assistant over plain HTTP
  asks for your consent first, diagnostic logs hide bare tokens, and turning off authentication for
  remote commands now asks for Touch ID or your Mac password. Erasing all vehicles also asks
  Polestar and Volvo to end the saved sessions.

- **Cached house-meter readings are private to your macOS user.** The cache folder and files in `~/Library/Caches/Hisingen` no longer allow other accounts to read them, and the privacy documents describe what they hold.

- **Erasing all vehicles now reports Keychain failures.** Hisingen remembers which account bundles still need deletion so you can retry after restarting. Erasing one vehicle keeps account credentials.

## [3.1.2] - 2026-12-07

### Added

- **Charger Details show the cable lock and lifetime energy.** NexBlue, Easee and Home Assistant chargers already reported both; they now appear in the card, and the lock state is left out once the reading is stale.

- **The handover pack now includes your maintenance log.** Entries you recorded in Hisingen are exported as `maintenance-log.csv`, oldest first, and the summary counts them; the VIN column is written only when you choose to include identifiers.

- **Added macOS power-user integrations, extended CLI, ENTSO-E session pricing, and capacity-peak grid tariffs.** Shipped a detachable resizable dashboard/history window, a `⌘K` Command Palette, user-configurable global hotkeys in Settings, an AppleScript dictionary (`Hisingen.sdef`) and macOS Service (`Insert Hisingen Vehicle Status`), 7 additional Control Center controls (stop climate, tailgate, windows, engine), `hisingen cli` subcommands for `routines`, `chargers`, and `export sessions`, an ENTSO-E day-ahead estimate (without taxes or supplier markup) for imported charging sessions when the currency is euro, and Grid Tariff presets for Ellevio (`effektavgift` peak-kW model), Radius Denmark, Germany, and Liander Netherlands.

- **Reading Freshness, API Diagnostics, and Exterior Specs surface three previously unwired provider fields.** Polestar Data Portal `metaEventId` values are now preserved on `SnapshotFreshness` and shown as info notes on Reading Freshness rows, portal `error.requestId` correlation IDs are logged and searchable in the API Diagnostic Inspector, and Volvo's `numberOfDoors` specification now appears in Exterior & Styling.

### Changed

- **Test coverage is now gated per layer.** The single 34% line-coverage floor became 37%, and the model, services, widget service, CLI, support, app and UI layers each carry a floor of their own, so one layer can no longer fall near zero behind a healthy total.

- **Dependabot now watches the Windows port's NuGet packages.** `.github/dependabot.yml` gains a
  weekly `nuget` entry for `/Windows` with the same seven-day cooldown, and `THIRD_PARTY_NOTICES.md`
  lists the Windows packages and their licenses.

- **Build, CI and testing docs match the code again.** The signing notes now say Sparkle is re-signed with the Developer ID, the testing strategy lists the real test layers, live probes and render tests, the contributor and getting-started guides name the pinned toolchain and every dependency, and the home-charging guide covers ENTSO-E European spot prices.

- **Live grid carbon now supports all configured European spot zones, and Norway no longer shows a missing-presets notice in Grid Tariff.** `ElectricityMapsClient` resolves Electricity Maps zone IDs for `NO1`–`NO5`, `DK1`–`DK2`, `FI`, `DE`, `FR`, `NL`, `BE`, and `AT` alongside Sweden's `SE1`–`SE4`, and `GridTariffRegion.hasPublishedRates` now includes `.norway` to match the shipped Elvia preset.

- **A failed first fetch now offers Open Settings beside Refresh Now.** The error panel used to
  leave the Refresh button as its only action, which does not help when the account needs a new
  sign-in. The header gear keeps the ⌘, shortcut.

- **Polestar refreshes reuse one connection.** Each read used to open and tear down its own TLS connection; the app now keeps one HTTP/2 connection to Polestar open between calls, drops it after a failed call, and closes it after a minute without one.

- **Faster, lighter vehicle refreshes and data fetching.** Parallelized provider fetch waterfalls and composite session lifecycles, added per-endpoint TTL caching and `DATA_NOT_AVAILABLE` backoff for Polestar Data Portal, removed redundant `/v1/vehicles` entitlement probes on healthy portal sessions, bypassed display TTL caches on manual refreshes, replaced byte-by-byte `AsyncBytes` iteration with chunked `URLSessionDataDelegate` accumulation in `HTTPExchange`, added throttled live-stream widget updates and shared 429 rate-limit coordination, and added immediate interruption and per-brand rate-limit backoff to `GarageScanner`.

- **Domain and Support are now separate SwiftPM modules, so the compiler enforces the layering.** `HisingenSupport` (localization, formatting, units, CSV/XLSX, PKCE, VIN) and `HisingenDomain` (the vehicle model and the pure logic over it) build as library targets with the app depending on both. Domain can no longer reach into Services, the provider DTOs or UI; the record, unit, command-catalog and report types it needed moved down from Services/UI, the AppKit and preference-backed parts of the exporters moved up. The change is internal and moves no user-visible behavior.

- **The Windows localization baseline dropped 333 stale entries.** `verify-windows-l10n.py
  --update-baseline` retired literals that are keyed now; 807 unlocalized literals remain tracked.

- **The Windows shell's three largest classes are now split into partial files by responsibility.** `App`, `MainWindow` and `LogPage` keep their names, namespaces and behaviour, but their code moved from three files of 3,000 to 4,000 lines into 42 files of 70 to 870 lines each, named after what they hold (sign-in, command handling, tray, charts, export and so on). `docs/windows/ARCHITECTURE.md` lists the layout.

### Fixed

- **Scrubbing the charging-curve chart no longer recomputes the whole curve.** The chart geometry is now built once per curve and only the hovered point is recalculated while the pointer moves.

- **Home chargers ignored a date-form `Retry-After`, and NexBlue hid its own errors.** Direct chargers
  parsed only delta-seconds, so a date header became "no wait". They now use the shared
  `ServiceResponseClassifier.retryAfter`. An unclassified NexBlue failure keeps the vendor message
  instead of an empty one.

- **The pre-commit hook carried a dead check, and `make test` used live credentials.** The hook
  dropped an unused `case` and writes its localization log through `mktemp`. `make test` now defaults
  to `HISINGEN_BUILD_CONFIGURATION=fixture`, matching the documented command, unless the caller names
  another configuration.

- **The garage scan ignored sleep, a dropped network and sleeping cars.** A pass could start while the Mac was
  going to sleep or had no network path, and it asked every parked car for the same old reading every
  five minutes. A pass now waits out sleep and a missing network, runs once 20 seconds after wake, and
  skips a car whose last reading was old for 30 minutes.

- **The macOS app did not compile with the pinned Xcode 26.3.** The parallel telematics read
  returns a `GraphQLResponse` across actor isolation, so the response type is now `Sendable`
  whenever its payload is.

- **History pruning ran only at launch and always rewrote the whole database file.** A menu-bar app
  that stays open for weeks never pruned again. The weekly prune is now re-checked every six hours,
  skips overlapping runs, drops `trip_tags` rows whose trips have aged out, and runs `VACUUM` only
  when a quarter of the file or 16 MB is free space, so the writer lock is held far less often.

- **The Home Assistant component rewrote its store every minute and could stall on a hung service call.** Idle ticks now write
  only when the saved payload changed. Each charger has its own lock, and the `tibber.get_prices`
  and `switch` calls time out after 30 seconds instead of holding that lock indefinitely. The
  component also unsubscribes its tick and state listeners and saves once more when Home Assistant
  stops.

- **The home charging clock redrew every observing view four times a minute, day and night.** The
  published clock now changes once a minute, which is the finest age the screens show, and the task
  that feeds it stops while the Mac sleeps and restarts on wake.

- **More controls work without a mouse.** The vehicle image on the Info tab opens full size with Return when focused, vehicle opening zones answer VoiceOver's activate action, shortcuts cancelled while Hisingen is still launching stop waiting, and Escape hides the floating charging panel when it has focus.

- **Keyboard focus was invisible on the selected tab and easy to miss elsewhere.** The focus mark was a 12 pt
  stub that sat on top of the selected tab's own underline. Pressable controls now underline their
  full width when focused, and the tabs draw a 2 pt outline instead.

- **Eight pop-up menus were announced without a name by VoiceOver.** The engine runtime, software
  install delay, history report period, location trigger event, recurring report cadence, calendar
  lead time, panel size and content density pickers hid their label and gave no accessibility
  label. Each now has one, and `Scripts/verify-ui-discipline.mjs` gains a `pickers` gate that
  fails on any new empty-title `Picker`.

- **Refresh cancellation and telemetry freshness are preserved across concurrent fetches.** In-flight HTTP reads, Data Portal fetches, and garage scans now propagate task cancellation cleanly without overwriting fresher telemetry readings.

- **The release workflow named the appcast seed branch after `main`.** The `seed-sync` job
  overrode `TAG` with `github.ref_name`, which is the branch on a manual dispatch, so the seed PR was
  titled and branched for `main` instead of the release. The job now inherits `inputs.tag`, and a
  release-pipeline test guards it.

- **The setup pass never confirmed the Recommended and Safe presets.** Both buttons applied their
  settings but passed no preset id, so the checkmark that marks the applied preset never appeared.
  They now show it like the Remote Controls preset does.

- **Saving a vehicle snapshot no longer takes database locks on the main thread.** `VehicleStateStore.save`
  queued only the history passes; the snapshot write still ran inline behind `historyBarrier` and
  the writer lock, so a history pass or the retention `VACUUM` could freeze the menu bar panel.
  The write, its activity rows and the history passes now run in order on the history writer,
  `snapshot(for:)` answers from an in-memory copy until the row lands, and snapshot and baseline
  reads use the WAL reader connection.

- **Energy and weather feeds can no longer stall or flood the app.** Optional third-party answers are now cut off while they download once they pass the size limit, the whole exchange is bound to 15 seconds, and the grid carbon lookup is cached for 15 minutes (2 minutes after a failure) instead of asking every refresh.

- **Volvo reading dates lost the hood, tailgate, sunroof and brake timestamps.** A second pass in the
  telemetry mapper overwrote the per-endpoint dates with a narrower subset and switched `max` to
  `min`, and it could erase a date outright. One pass now keeps every field, including the fuel and
  statistics fallbacks for battery and range.

### Security

- **Five error logs wrote raw error text as public.** The database transfer, launch-at-login and
  CLI local-host failures now pass the text through `DiagnosticRedaction.redact` before it is logged
  with public visibility.

- **Widget and Control Center commands skipped the confirmation sheet.** Lock, climate and other routine controls tapped on the desktop widget or in Control Center ran as if they came from the app. They now carry their own `.widget` origin and always ask you to confirm before anything is sent, as the README describes.

- **The Windows CLI pipe clients and URI launcher were less strict than their servers.** Both pipe
  clients now set `PipeOptions.CurrentUserOnly`, matching the listener, and `SystemUriLauncher` opens
  only `https` URIs.

## [3.1.1] - 2026-12-03

### Fixed

- **Windows release stages now use deterministic UTF-8 for release metadata.** Changelogs,
  manifests, checksums, notarization state and command output no longer depend on the runner locale.

## [3.1.0] - 2026-12-03

### Fixed

- **App Intents packaging could select the wrong module's compiler flags.** Metadata generation
  now matches the complete module name and refreshes flags captured by the old selector.

- **`make app` could fail while generating App Intents metadata with Xcode 26.3.** SwiftPM now
  logs a `swiftc` driver command with a response file instead of a direct `swift-frontend`
  invocation. The metadata step now captures and expands that command safely, so local and CI
  package builds continue to produce `Metadata.appintents`.

- **The Car category filter could cut off its last choice at narrow window widths.** The category
  strip now takes the remaining toolbar width while the jump and report menus retain compact
  icon-sized hit targets.

- **CI can now package a universal app after retrying failed jobs.** Architecture artifacts keep
  stable names, so a packaging retry downloads the successful ARM64 and Intel builds instead of
  searching for a retry-numbered pair that was never rebuilt.

- **Release builds no longer expose or activate demo mode.** A development toggle cannot carry
  sample telemetry into an installed app: production builds ignore and remove the persisted demo
  flag, and the account settings switch is available only in debug builds.

- **A newer development build could make the installed app show empty history.** Schema 12
  monthly rollups and schema 13 currency provenance came from a side branch that was not in
  `main`. Current builds now migrate and open schema 1 through 13, including the early schema 13
  variant whose charging currency column was added after its version bump.

- **A trip no longer splits when the available distance counter changes.** Hisingen keeps one
  journey across odometer, automatic-trip and manual-trip readings, and uses the reported
  consumption samples without counting a parked duplicate.

- **Windows release checkpoints can read an earlier app version reliably.** Historical plist
  bytes now stay binary until parsing, so the release job no longer depends on the runner locale.

## [3.0.4]

### Added

- **The Tibber Pulse house meter shows main-fuse headroom.** Open House Meter on the charging
  card to see the reported phase currents and voltages, available amps against the main fuse,
  and today's imported energy and Tibber cost when reported.

- **Volvo now shows weather at the car.** With Vehicle Weather enabled and Volvo location access
  granted, the dashboard shows current conditions and departure forecasts, including rain and
  road-ice advice. Outdoor temperature is included with recorded trip telemetry.

- **Now and the charging mini panel explain slow charging.** The explanation uses current car
  and charger limits, load balancing, fuse headroom, and battery readings where available.

- **The charging planner supports more European spot prices.** Choose a bidding zone from Norway
  or another supported market and connect a personal ENTSO-E Transparency Platform token to see
  spot prices and suggested charging windows in the published currency.

- **See the estimated cost of an ongoing home charge.** Now and the charging mini panel update
  as the charger's energy meter increases. The home charger card also compares the cost with
  charging immediately when both periods have price data.

- **See the household’s three largest hourly demand peaks this month.** Swedish households can
  choose how hours count and set an optional estimated demand cap for suggested charging windows.

- **See solar charging advice at home.** The Charging Planner compares current grid export and
  forecast panel output with the planned charging rate while the paired vehicle is below its
  charge limit.

- **Privacy & Data can export and restore SQLite database backups.** The export is a complete,
  unencrypted copy of the local database, created owner-read/write only and carrying no
  signature. Restore checks the file's structure only, writes a `.pre-restore` snapshot of the
  current database first, and keeps custom themes, cached vehicle images, price data and
  provider backoff state. Saved locations and vehicle identifiers are in the file; accounts and
  Keychain credentials are not.

- **Log shows estimated efficiency for metered AC charges.** Sessions that add at least 15
  battery percentage points show the estimated share of charger energy that reached the battery,
  with a range for rounding and context for energy used by other vehicle systems.

- **Windows quick actions now acknowledge their state with motion.** Now cards stagger into view,
  respond to pointer and keyboard presses, roll changed readings, replace lock symbols, and show
  sending, waiting, climate and charging cues while respecting reduced motion and hidden panels.

- **Windows App Installer packages can check for updates.** Settings and the tray use the registered HTTPS channel, and Windows verifies and installs signed packages. The package script can generate the channel descriptor.

- **Added Windows authorization request builders.** Outbound Volvo and Polestar URLs carry S256 PKCE,
  exact redirect and scope parameters, with tier fallback and grant-specific client selection.

- **Added Windows automation contracts.** Schedules, geofences, calendar and price triggers, routines and per-rule deduplication are ported with tests.

- **Automation rules can now be authored and evaluated.** Schedule, geofence, calendar and price rules are persisted in schema version 2 with per-vehicle targeting and fleet opt-ins; named routines, broadcasts and recurring reports run through the same command authority as UI and CLI. Parameterised commands receive canonical defaults but never invented identifiers, and occurrence claims, retention caps and bounded dedupe sets keep repeated runs safe.

- **The Windows app shows every picture the image service has for your Polestar.** Settings, Vehicle Presentation downloads them into a gallery, and choosing one makes it the picture on Now and Car.

- **The Windows app lets you choose the Polestar image angle and draws an outline without one.** Settings, Vehicle Presentation picks the studio render; Polestar 2, 3 and 4 show their outline until a render is downloaded.

- **The Car tab now renders the full vehicle record.** Twenty-five sections cover factory identity, powertrain, warranty and service forecasts, battery health and diagnostics, capabilities and provider scopes, trip computer, connectivity, fluids, air quality, activity and reading freshness, with group filters and a jump menu. Missing values show explicit reasons, data warnings carry provenance, and VIN, report, handover and passport exports honour privacy redaction.

- **Added a Windows CLI command table.** All 33 vehicle commands resolve by CLI or source case name, and
  the parser produces requests without dispatching writes or bypassing explicit authorization.

- **Added a Windows command authority.** All 33 vehicle commands pass opt-in, capability, scope, parameter
  and owner-confirmation gates before a fake write, with an atomic duplicate guard, per-command cooldowns
  and independently authorized undo.

- **All 33 remote-command cases are now describable and reachable.** An availability API reports per-command reasons, capabilities and opt-ins can be applied atomically, parameters are validated against a complete schema, and confirmations expose a masked vehicle identity. The provider sink routes every case through the authority and records durable, scoped receipts with bounded confirmation and undo windows; Hello verification fails closed when unavailable or cancelled; and CLI read verbs return real host-supplied data.

- **The Windows app now composes its persistence authorities at startup and connects a real refresh-to-tray path.** Trip history, command receipts, retention, DPAPI credentials, the sign-in coordinator, the telemetry recorder and two registered provider adapters are constructed in the app entry point, and a session host drives discovery, selection, guarded recording and tray projection. With no signed-in session the adapters fail closed — no car, reading or zero is invented.

- **The Windows development publish now produces a standalone executable and an installer too.** Alongside the self-contained archive, `publish-development.ps1` writes a single-file EXE and an unsigned development MSIX with SHA-256 sidecars, so one command prepares all three local artifacts without a release tag or signing certificate.

- **Windows Settings has a Diagnostics destination.** It shows provider status, last refresh and the reported rate limit, and exports the redacted log as a zip; missing host services are reported instead of shown as healthy.

- **Windows can build an installer and a standalone executable together.** The distribution script combines the MSIX and single-file builds and requires an explicit signing or unsigned development choice.

- **Windows global shortcuts are editable.** Settings → Language & Units offers navigation, refresh and panel shortcuts; invalid values are rejected and the field reverts to the last working shortcut, and conflicts name the combination while the previous shortcut keeps working.

- **Added Windows electricity pricing and trip-cost attribution.** VAT, markup, retail cost precedence and
  plausible consumption bounds are ported with deterministic tests.

- **Added a static export audit for Windows.** A pure check inspects named documents for raw VINs,
  unconsented coordinate fields or pairs, tokens and keyed secrets, and JSON properties outside the
  caller's allowlist, with tests over documents from the real exporters and injected negative controls.

- **Windows surfaces actionable failures in the window.** Refresh, sign-in, restore and hotkey failures now appear in the existing notice area instead of existing only in the log, and the refresh catch handles only expected transport, storage and data errors.

- **Windows gained a floating charging panel.** While the car charges it shows the battery and power readout above other windows without stealing focus; the reader can drag it, dismiss it with the close button or Escape, and both its position and the auto-show choice are kept in preferences. The close control is named and described for Narrator using the existing resource keys (English fallback until the translations are reviewed).

- **Added Windows battery-health and charging-cost-split calculations.** State-of-health estimation, capacity
  references, fused medians, home/public cost buckets and fallback counts are ported with tests.

- **The Log tab is now a History dashboard rather than a list.** Native charts cover efficiency, charging by month, distance over time, driving patterns and per-session curves, with text tables and accessibility descriptors; sessions and trips gain search, filters, sorting and drill-down; thirteen observed sections render explicit absence states; and CSV, JSON, GPX and text exports use the existing redacted exporter. Custom date ranges are bounded by stored data and the truncation notice reflects the rows actually drawn.

- **Added Windows history export.** CSV, GPX, JSON, text and spreadsheet-compatible output honour location consent, provenance and VIN redaction.

- **Added Windows history insights and period reports.** Periods, groups, curves, cost attribution, fuel economy and CSV/text reports are ported with tests.

- **Added Windows history retention and erase scopes.** Per-category horizons, open-warning preservation,
  cache caps, recursive location scrubbing and sample/session/location/erase scopes are ported with tests.

- **Added a scoped Windows history store.** Charging, consumption, activity, warnings, diagnostics, health,
  fuel, maintenance, trip metadata and cache rows share one SQLite database with retention, version upgrades,
  recoverable scoped erasure and startup resume for pending erases.

- **Added a normalized Windows home-charging model.** NexBlue, Easee, Zaptec and Home Assistant states stay
  separate from vehicle state, with current-limit bounds, session deduplication and fresh receipt checks.

- **The Windows app now offers jump-list tasks for refresh, Plan and car switching.** The taskbar jump list is built with Win32 `ICustomDestinationList` so unpackaged development builds work without package identity. Tasks carry only fixed navigation tokens and a car index; no provider, account or VIN is written into shell storage.

- **Windows user-visible literals are now ratcheted in CI.** A standard-library check scans the WinUI app's C# and XAML for unkeyed English copy, masks sanctioned lookup helpers, resources with `x:Uid` and diagnostic identifiers, and fails on any new literal while the committed baseline shrinks as strings are keyed. Single-word copy is covered too; UI notice messages from `ReportFailure` are treated as user copy, not diagnostics.

- **Added explicit live read-only transport paths for Volvo and Polestar.** Credentials come from runtime environment
  variables, verification requires an explicit allow-live flag, tokens stay in memory, and no vehicle command is sent.

- **Windows shell strings now live in UTF-8 JSON files, with a scratch-only pseudo-localization pass.** The sync script loads its 21 tables from `Windows/scripts/shell-strings/` and still produces the committed `.resw` files (the check tolerates CRLF/LF differences). `--pseudo --pseudo-out DIR` writes accented, fixed-length-marked resources to a caller-supplied directory for layout checks without touching `Windows/src/Hisingen.App/Strings`.

- **Functional gaps close on Windows.** Capability-aware Now, Plan, Log, Car, and Settings states distinguish real readings and supported actions from unavailable provider data.

- **Windows integration and backing features now fail closed across charger, pricing, refresh, automation, notification, CLI, diagnostics, and update flows.** Cached readings retain explicit age and source semantics, provider replies are validated and deduplicated, uncertain commands remain unconfirmed, and lifecycle transitions respect cancellation, local time, and provider outages.

- **Build a Windows development MSIX from the self-contained app output.** The packaging script validates package structure and can sign with a supplied certificate already present in the current-user store.

- **Windows MSIX builds accept an explicit publisher.** Release builders can match the package identity to their signing certificate while keeping the development publisher as the default.

- **A ranked plan for the Windows port was added.** `docs/windows/NATIVE-MOSCOW.md` lists current
  defects and the Must, Should, Could and Won't work for native Windows integration.

- **Applied ported theme role colours to the native shell.** The main window now binds to accessible
  theme resources with the documented light and dark contrast values.

- **Added a Windows notification policy and redactor.** Default switches, quiet hours, urgent bypass,
  VIN/coordinate/token redaction, stale suppression and typed activation are ported with tests.

- **Added Windows Now and Plan contracts.** Quick controls, card placement, schedule occurrence and cheapest-window planning are ported with tests.

- **Added a Windows OAuth callback authority.** One-time PKCE state accepts only exact registered redirects and
  rejects expired, colliding, cross-account and replayed callbacks.

- **First launch now shows the welcome and sign-in pages, and appearance follows the system.** The app previously opened straight into the five-tab shell with no onboarding step. A non-transferable completion flag now drives a first-launch branch that hosts the welcome flow inside the main window, and a new appearance service renders a coherent light/dark palette and reacts to system theme changes. Sign-in transport is still reported as unavailable until a real coordinator is injected; no login or token is fabricated.

- **Installed Windows builds can launch at sign-in.** The General setting controls the Windows startup task for MSIX installs and keeps the existing behavior for standalone builds.

- **Windows pages show more of what the car and app already know.** Now names the next saved
  departure, its readiness verdict and the latest stored charging session. Plan shows the climate
  temperature and driver seat and steering wheel heating when a Polestar reports them. Car adds
  fluid warnings, the time of the parking report and battery capacity when the provider supplies
  it. The Log footer names the chosen sample retention.

- **Plan can set the temperature for the next Polestar climate start.** Adjusting it saves the preferred setpoint in Hisingen without sending a command to the vehicle.

- **Plan saves driver-seat and steering-wheel heating for the next Polestar climate start.** Hisingen offers these choices when the selected car reports support.

- **Windows can keep the PC awake during a displayed charging-plan window, off by default.** With
  both planner auto-start and Keep the machine awake enabled, the app holds a continuous
  system-required execution state until the displayed candidate window ends, and releases it when
  either preference turns off. This guards the displayed candidate only; S10's auto-start host will
  decide when charging actually starts.

- **Windows Polestar climate commands accept seat and steering-wheel heating settings.** Temperature supports half-degree steps and omitted heating settings remain unchanged.

- **Polestar sign-in can now use an embedded browser.** The Windows app opens the authorization page in a WebView2 window that intercepts the redirect before it navigates, so the callback does not have to be pasted back. If WebView2 is unavailable or fails, the app falls back to the system browser and the existing paste handoff; no cookies, codes or tokens are logged.

- **Added a fixture-driven Polestar provider adapter.** Consumer, Data Portal and augmented modes, provenance and quota preservation are ported with tests.

- **Polestar remote commands are available on Windows.** Authorize remote commands in Settings
  for the signed-in Polestar account. Hisingen checks what the selected car supports and uses
  Windows Hello where owner confirmation is required. If a reply times out, the receipt says
  the command may have reached the car.

- **Added Polestar schedule command transport for Windows.** Supported cars can send daily charging and climate timer changes through the existing command authority.

- **New Polestar sign-ins now require the car's VIN.** The reader enters it on the sign-in page, it is normalized to a 17-character ISO-form value, and the account must actually list that car. A mismatch reports an explicit failure instead of selecting a different vehicle; only a SHA-256 hash of the VIN is stored for later restore.

- **Added Windows protected credential storage and token lifecycle.** Secrets are scoped by provider, account and
  grant under DPAPI, and refresh is single-flight with rotate-on-use persistence and stale-session rejection.

- **Added a Windows provider command router.** All 33 cases map to a capability and grant; writes require a
  write grant, unsupported variants are refused, and delivery and observed receipts stay separate.

- **Added Volvo and Polestar telemetry contracts.** State/token mapping, drivetrain discovery, partial-response
  detection, provenance-aware decoding and bounded gRPC frame handling are ported with tests.

- **Windows can connect a read-only vehicle account from onboarding or Settings.** Browser
  authorization starts vehicle discovery, and Now and the tray panel show the battery and charging
  readings the selected car reports.

- **Added Windows charging-completion, readiness and schedule-validation contracts.** Freshness, completion
  estimates, readiness checks and stable validation codes are ported with deterministic tests.

- **Added a Windows refresh authority.** Vehicle readings are isolated by provider, account and VIN, with
  cancellation on account or vehicle switches, partial-value reporting, stale markers, suspend/resume and
  privacy invalidation.

- **Added a pure Windows refresh lifecycle policy.** Sleep, wake, network changes and rate-limit windows now share
  one decision table with the scheduler, covered by an exhaustive test matrix and scheduler cases for suspend during
  a rate limit, in-flight network loss, resume while offline, network flapping and rate limits after resume. Vehicle
  polling now uses the same 2/10/30-minute cadence as the refresh policy.

- **Added a Windows local release audit.** Local build-input checks are reported separately from hosted CI, signing and hardware gates.

- **Windows Plan can save local departures for the selected car.** Create, edit, or delete a local departure and choose its days. Supported Polestar onboard timers can also be edited, and supported climate timers can be deleted.

- **Added Windows settings controls.** Appearance, language and units, electricity price, VAT and currency, quiet hours, privacy, location history, history retention, automations, launch at sign-in, and settings export and import have controls on Windows. Each control says whether Windows uses its value yet.

- **Added the Windows tab and card layout editor.** Settings → Tabs & Cards shows, hides, orders, adds and resets cards and custom tabs, and saves each change. The main window does not use the saved layout yet.

- **Added the nine shipped themes to Windows, in light and dark.** Each palette uses the colours of its macOS counterpart, and the theme and appearance choices in Settings now change the window.

- **The remaining Settings actions have host handlers.** Grid API keys are stored in protected per-user storage, saved rules can be run through the shared command authority, and the update-check button is disabled with a stated reason until a real updater exists.

- **Added a Windows settings catalog.** All 28 searchable destinations, ordering, gating and the transfer allowlist are ported with tests.

- **Windows Settings adds account history erasure, location clearing, and sample pruning.** Each action confirms its scope, and an opt-in can erase the selected account’s history at sign-out.

- **Settings can customize the Now quick controls.** Choose which controls appear and whether the charge limit changes in steps of five or ten percentage points.

- **Settings now exposes the macOS surfaces that were previously placeholders.** Account credential forms and account switching, remote-command permissions and per-scope grants, garage and vehicle references, a custom theme editor, Home Assistant and tibber/grid-tariff/house-meter setup, a four-trigger automation rule editor, the full notification set, database statistics and scoped erase confirmations, and richer electricity and update controls are reachable. Values are validated against the source ranges and every host action reports an honest failure when no subscriber is available.

- **Settings adds Tray and Charging Stat Order panels.** Control which details appear in the Windows tray and taskbar, and reorder the reported charging stats on Now.

- **Settings shows the selected car’s capability matrix.** Filter readings and discovered commands by status, or export the full table as CSV without vehicle or account identifiers.

- **Windows keeps a log file and can export it.** Startup failures and unhandled exceptions are written to a size-limited log with VINs and tokens masked, and Settings → Privacy exports it as a zip file.

- **Added Windows vehicle notification rules for charging start, charging complete and low battery.** Each alert is decided from the previous and current reading, so an unchanged state repeats nothing, a missing reading never triggers, and the VIN stays out of banner text.

- **Control+Alt+P now opens and closes the Windows compact panel from any app.** If another app already owns the combination, Hisingen leaves it alone.

- **Added Windows refresh scheduling.** Cadence, jitter, failure backoff and rate-limit windows follow the macOS refresh policy, and refresh pauses across sleep and network loss and resumes on wake or network return.

- **Launch at login now works on Windows.** The setting adds Hisingen to your per-user startup entries, repairs the entry when the app moves to a new folder, and shows a message when Windows refuses the change.

- **Log can share a period report through the Windows share sheet.** The Share button asks for confirmation, names what leaves the app, withholds the VIN, and includes coordinates only when location consent and a separate per-request choice both allow it.

- **Added Windows ports of the shared limit-stepping, climate-countdown and statistics calculations.** Windows
  and the Swift harness now read the same 29 deterministic vectors for these calculations.

- **The Windows shell now feeds its pages instead of showing placeholders.** Freshness, readiness, attention, weather and capability data reach Now and Plan; the charging planner, home-charger and command-receipt cards are mounted; all nine quick controls render with refusal reasons; saved timer rows replace the empty schedule list. Interface language and quiet hours are applied at startup, identity is masked when privacy redaction is on, and a one-time setup pass with three presets and explicit remote-command consent follows the first sign-in. Expired restored sessions are reported instead of appearing signed in.

- **Added a Windows sign-in coordinator.** One-time callbacks, protected token storage, consent bridging and sign-out purging are connected with fakes.

- **Tagged releases now attach a standalone Windows executable.** `Hisingen-win-x64.exe` sits
  beside the macOS downloads, bundles the .NET and Windows App SDK runtimes into one file and
  launches without an installer. Its hash is included in `SHA256SUMS` and its build provenance is
  attested alongside the other downloads. It is unsigned and has no updater or registered protocol
  handler, so automatic updates and sign-in callbacks still need the signed MSIX distribution.

- **Added Windows tab and card composition.** All 80 persistent identifiers, aliases, placement modes, migration and feature gating are ported with tests.

- **Charging progress now appears on the Windows taskbar button.** While a car charges, the window's taskbar button shows a progress bar and a small battery overlay with no vehicle or location data. The indicator clears when charging ends, the window hides or the user signs out.

- **Added Windows theme contracts.** Nine shipped themes, source raw-value migration, WCAG contrast checks
  and vehicle/brand/global override resolution are ported with tests.

- **Windows connects to Tibber and Perific from Electricity settings.** Select a verified Tibber home for charging prices or a Perific meter for reported household energy. Credentials are kept in protected local storage.

- **The Windows tray panel exposes Quick Controls to assistive technology.** Use the keyboard or a screen reader to refresh, control locks and climate, manage available vehicle timers or software, and name a charge location on supported vehicles.

- **The Windows tray now offers the macOS command breadth.** Twenty-three command rows cover locks, climate, flash and honk, tailgate, windows, charge overrides, timers, OTA and saving a charge location; disabled rows explain why. The tooltip can list the whole fleet, accessibility actions are exposed for the host to attach, and a dismissible notice banner and a movable, always-on-top floating charging panel are available to the shell. Commands are only requested, never dispatched from the tray.

- **Added a car summary, quick controls and car switching to the Windows tray menu.** The menu shows car, battery, range and reading age, and the tooltip adds the charge finish time.

- **Added one typed HTTP client factory for the Windows provider clients.** Named clients share a no-redirect, proxy-aware handler with a 10-second connect timeout, per-client timeouts and buffers, and a single GET-only Retry-After retry. Clients belong to the factory, so disposing a transport no longer disposes a shared client. No new package is needed: the in-repo `TypedHttpClientFactory` mirrors the named-client shape of `IHttpClientFactory` without a locked-restore change, and a future migration to `Microsoft.Extensions.Http` keeps the same names and policy. Command delivery is unchanged: gRPC uses HTTP/2 exact with an infinite overall timeout, and writes are never retried.

- **Windows records vehicle charging sessions from dated telemetry.** The recorder keeps each car’s active session across restarts and writes completed sessions to Log. Energy remains unknown when the power reports cannot support an estimate.

- **Windows refresh follows sleep and network changes.** Refresh pauses while the device sleeps,
  resumes when connectivity returns, and polls active cars more often than idle or offline cars.

- **Added Windows vehicle specification contracts.** Category order, availability precedence, provenance, warranty and service forecasts are ported with tests.

- **Windows can discover the commands a Volvo reports for a selected vehicle.** Unsupported commands remain unavailable, and command writes remain gated until authorization is verified.

- **Added a fixture-driven Volvo provider adapter.** Sign-in, discovery and telemetry run through an injectable transport with scoped grants and partial-response semantics.

- **Volvo ships read-only in the first Windows release.** The command transport stays empty and the shared authority grants no Volvo write capabilities, so Now, Plan and tray command controls stay disabled until a registered account and a reviewed command transport exist.

- **Windows Settings can start Volvo remote command authorization.** The app requests scopes for commands the selected Volvo reports, then verifies the Volvo account when the callback is submitted.

- **Added development templates for the future winget and Store listings.** `Windows/packaging/winget/`
  holds a clearly labelled placeholder manifest and a field checklist, and
  `Windows/packaging/store/listing.md` lists what can be drafted now and what is blocked on the
  signed MSIX (M15) and the M16 distribution choice. No publisher identity, package identifier,
  download URL, hash, logo or screenshot is invented, and `winget validate` is expected to fail
  until real installer values exist.

### Changed

- **Changelog entries are one small file per change.** Every change used to edit the same
  section of `CHANGELOG.md`, so any two open pull requests conflicted. A change now adds a file
  under `changelog.d/`, and release preparation moves the fragments into the new version's
  section and removes them. No change to the app.

- **The release pull request follows main.** When Auto Release updates an open release
  branch, it adds the new changelog fragments to the release notes before rerunning checks.
  A merge conflict stops the update and leaves the remote branch intact.

- **A failed main CI run is re-run once, and the release steps are written down.** A flaky job on
  a main push used to hold Auto Release until someone re-ran it by hand, usually after main had
  moved on. Retry Main CI now re-runs the failed jobs once and records the first failure in the
  run summary. The release documentation describes the order that avoids a stale release pull
  request and how to turn on the merge queue.

- **The shared build lane clears itself.** `Scripts/build-lane.sh run` claims the lane
  for one command. It records the running processes and uses a lock so two callers
  cannot claim the lane at once while recovering from a crash.

- **Pull-request CI now avoids redundant and premature work.** Drafts wait for the
  ready-for-review transition, and ready pull requests no longer repeat release packaging.
  Both native test architectures still run for ready code changes, while packaging remains
  required for main and merge-group runs.

- **Integration tests cover OAuth contention and repeated clock hours.** A subprocess exercises
  the refresh lock, a planner fixture checks negative prices at the autumn clock change, and
  Data Portal fixtures use a fixed request-budget clock.

- **The vehicle API docs reflect the readings Hisingen uses.** They cover Polestar Data Portal
  reads and document Volvo fuel, brake, warning, engine-status, and command fixtures.

- **CI now preserves every merged commit and reduces advisory runner contention.** Main
  runs use commit-specific concurrency, PRs no longer launch CodeQL, and manual CI skips
  packaging. Production release code runs only from trusted `main`, with distribution
  credentials validated only in the jobs that use them.

- **The CLI can use the running app’s vehicle session.** Live refresh and send requests use the
  same-account local connection. Standalone mode still works when the app is closed.

- **The localization audit drops 389 resolved exceptions.** The remaining exception covers
  the amperage format with a nonbreaking space.

- **Pull requests no longer restart green CI whenever `main` advances.** Branch protection still
  requires `ci-required` and conflict-free merging, while the merged `main` commit receives the
  complete CI and release-validation run.

- **Polestar snapshots retain more undecoded telemetry.** Air quality, exterior, health,
  odometer, connectivity, and software readings keep fields the app does not yet interpret.
  Data Portal snapshots mark software update status as unavailable.

- **Five large Swift source files are easier to navigate.** Menu commands, charging plans,
  history loading and recording, and vehicle readings live in files named for those tasks.

- **Widget updates do less work during vehicle refreshes.** The app reads the saved garage and
  writes widget files in the background. Identical readings share a timeline reload within five minutes.

- **The Windows Car page follows the redesigned layout.** The filter choices, model, car, VIN and figures come first, then parking and access, tyres, service, software and reading times, with the same data and commands as before.

- **Improved Windows CI change detection and evidence.** Shared Swift domain inputs now trigger the Windows contract checks, and the workflow preserves test reports for review.

- **The Windows tray flyout now shows the car, its range and its controls.** Left-clicking the tray icon opens a panel with car chips, battery and estimated range figures, the charge line with a target tick while charging, three spec columns, and Locks, Climate and Charging cards that open Now instead of sending a command. When the car service is unreachable it says so and offers Try Again; with no car it offers Sign in.

- **Windows loads Log history off the UI thread during vehicle refresh.** Settings updates reuse the history already on screen, and Now renders detail lines with a XAML template.

- **Windows Log calculates period results outside the page.** Range filtering, trends and empty states now share a testable presentation model.

- **The Log page reads more like a ledger.** Period and section rows sit under hairlines, the period figure is larger, unpriced sessions say Not priced, and a selected session leads with its total price.

- **The Windows app now follows the Hisingen design with native WinUI controls.** One shared
  style dictionary replaces the per-view sizes, fonts and system colours, and makes stock controls
  square. The window extends Mica into a title bar that holds the wordmark, text tabs with a 2px
  underline and a Settings button, and it gains Ctrl+1 to Ctrl+5, Ctrl+, and Ctrl+R shortcuts.
  Now shows battery and range as one figure pair with a full-width charge line, and its controls
  are square cards that lay out three across, two by two or in one column. Plan, Log and Car drop
  their filled boxes for figures over muted labels, hairlines and navigation rows. Settings has a
  text sidebar, a search box and a confirmation dialog for reset. Sign-in asks only for the car
  brand and whether you use a regular or a developer account; the account label field is gone.
  The compact panel and the tray menu follow the light, dark and high-contrast themes. Developer
  status text is gone from every view, and a missing reading shows as a dash instead of a blank
  or zero.

- **Redesigned the charging card on Windows Now.** Charging now reads as a live visual summary with power, time to target, battery progress and responsive reported specifications instead of one raw line per value, and the estimated range is shown as a whole number.

- **Now shows more of the selected vehicle’s reported data on Windows.** Charging, openings,
  tyres, warnings, weather, parking and fuel use the provider reports available to the account.
  A paired Home Assistant charger shows its own readings, and Polestar quick controls use
  the selected car’s capabilities and state.

- **The Windows Now page follows the redesigned layout.** Weather sits at the top edge, notices come before the model name, the car render shows when the car provides one, and each control card carries its state in words with its action at the foot.

- **Polished every Windows page around a responsive native layout.** Now, Plan, Log, Car, Settings and sign-in now reflow sooner, use clearer loading and empty states, expose better keyboard and screen-reader summaries, and avoid oversized desktop scaling.

- **The Windows Plan page follows the new layout.** It leads with the departure time, then the day ruler, timers, charging, the price planner and climate settings.

- **Made Windows charts more readable and connected more of the available history data.** NOW, Plan and Log now use clearer axes, labels, legends, scrubbing and text alternatives; Log adds odometer, mileage, peak-power, time-of-day, consumption/temperature, battery-health, current and voltage charts when those readings exist.

- **Windows pages use the whole window.** Pages flow into one, two or three columns as the window
  widens, and large windows scale type, figures and the car up to match. Fixed clipped text on Car,
  account and charger button rows, the tab layout settings and the tab strip. The smallest window
  is wider, so the header buttons no longer overlap the window controls, and the Log jump list
  shows section names.

- **Raised the pinned Windows build SDK to 11.0.100.** `Windows/global.json` now selects the
  newer SDK while the projects keep their .NET 10 target framework. The Windows build
  instructions and architecture notes reflect the new pin.

- **Remote-command consent moved from Windows onboarding to Settings.** Settings → Remote Controls holds the feature preset and an off-by-default permission that asks for confirmation; choosing the Safe preset turns it off.

- **Windows Settings and the welcome and sign-in pages use the Hisingen layout.** Settings has a text-only 220 DIP sidebar with an ink search rule, rows that sit under hairlines with square switches, and the welcome and sign-in pages share a centred 560 DIP column with a larger wordmark and an independence note.

- **Windows Settings runs large storage operations off the UI thread.** Settings archives, preference resets, privacy diagnostics exports and Log reloads after history erasure run on a worker.

- **Windows Settings are grouped by task.** Search opens the matching settings group, account and command access are together, and test notifications show their progress and result.

- **Windows publishes shell state on the UI thread.** Log refreshes discard results for superseded readings, and Settings and Now keep presentation decisions outside their page files.

- **The Windows shell follows the flat Hisingen design.** The header carries the wordmark, text tabs with a 2px ink underline on the header rule, and a 40px Settings button; pages use square control cards, 36px outlined buttons, and hairline-ruled rows in light, dark and high-contrast themes.

- **Windows uses the .NET HTTP client factory.** Named clients keep their existing timeout, proxy and retry rules.

- **The Windows tray icons are outline glyphs.** Each state has a dark-taskbar and a light-taskbar
  set drawn at 16, 20, 24 and 32 px, with amber for charging and climate and filled marks only for warnings.

- **The Windows tray, Now, Log and Car views now follow the approved HTML layout.** The compact
  panel keeps reported state and primary actions visible, Settings → Tray selects and orders up to
  six vehicle cards, Now and Car use adaptive two-column composition, and Log places the selected
  charging session beside its source records.

- **Windows checks both the selected Volvo and its account grant for remote controls.** A command must appear in the vehicle’s command list and have a matching granted scope.

- **Connected the Volvo command transport to the Windows command router.** Windows still requires a Volvo write grant and per-vehicle capabilities before dispatch.

### Fixed

- **A stopped live stream could still be open when its replacement connected.** Stopping the
  stream only cancels its task, and the connection closes when that task next runs. A new stream
  started in the same moment, such as the battery stream returning when a command's confirmation
  ended, could connect first and briefly leave two open. The replacement now waits for the stopped
  run to finish before it connects.

- **Public charging sessions stay out of residential spot estimates.** Hisingen records
  DC fast charging and sessions away from a known paired home location as public.
  Receipt totals take precedence over automatic estimates and stay fixed if Hisingen
  recalculates the energy delivered. Renaming a session keeps its existing price.

- **Close redaction gaps and preserve valid JSON in diagnostic exports.** Scrubbed `garageScan.lastError`
  and `vdmsDiscovery.reason` via `DiagnosticRedaction.redact`, fixed `bearerTokenExpression` to capture
  and preserve the `"Bearer "` prefix, and omitted over-budget (`>256 KB`) redacted API payloads cleanly
  with `"payloadOmissionReason": "tooLarge"` instead of byte-slicing JSON mid-syntax.

- **Expired sessions keep cached vehicle readings visible.** Choose Sign In in the notice to open
  account settings. With no cached readings, Hisingen opens the welcome sign-in screen.

- **Clearing the in-memory Keychain cache no longer hides saved credentials.** Invalidating the
  cache previously overwrote known keys with negative `nil` entries and missed newer integration
  items such as Home Assistant, Electricity Maps and direct charger credentials. It now drops all
  cached entries so the next read queries the backing store cleanly.

- **Choose a vehicle for scheduled actions and calendar preconditioning.** Unassigned rules pause
  in a multi-car garage. Location triggers act on the car that arrived or left. The planner
  keeps its window and sends the stop command to the same car even when you switch vehicles.

- **CLI runs and app refreshes share OAuth sessions cleanly.** Valid access tokens and refresh
  generations are persisted alongside fresh Keychain reads and an advisory file lock so
  `Hisingen cli` reuses the active grant instead of rotating single-use refresh tokens out from
  under the running menu bar app.

- **Battery preconditioning stays on the charging card.** The Polestar Developer Portal
  path now uses cabin climate telemetry for the climate card's activity and cycle times.

- **Polestar Developer Portal climate shows Starting.** The climate card shows this state
  while the car's cabin climate start is pending.

- **Retrying a Polestar session restore preserves a refresh already in progress.** A retry
  with the same credential can reuse the pending grant and its rotated token. A restore
  with a different credential cancels the earlier grant.

- **The Charging Planner and price alerts use the connected Tibber home's currency.** Alert levels
  are saved by currency, and gaps in the feed stay unpriced. NexBlue timers use the charger's
  time zone. Grid fees now count toward spot price plans, alerts, and charger session costs.
  Vattenfall's holiday schedule also includes May 1, Ascension Day, National Day, and Midsummer Eve.

- **Trip history recovers odometer distance after the Mac sleeps.** Trips keep using the same
  distance counter across brief stops to avoid double counting. Movement between odometer ticks
  can keep a trip open. The vehicle's long-term consumption average is excluded from individual trips.

- **Charging history keeps nearby sessions and their prices together.** Saved charge locations
  use their aliases, and nearby coordinate labels group under one location, including sessions
  recorded before the place was named. Charger prices retain their own currency. A place charged
  without a currency keeps its session count and energy in an "Unknown currency" row, and only
  the cost is left out of the total.

- **Parked charge history marks active conditioning separately.** Charge drops observed during
  cabin or battery conditioning have their own label. A drop while outdoor temperature falls
  into cold conditions includes a note about possible charge recovery after warming.

- **Vehicle weather stays aligned when the clocks change.** Departure forecasts and rain alerts
  use UTC timestamps to distinguish repeated local hours and skip the spring clock gap.

- **History now applies retention independently to each record kind.** Startup pruning includes persisted scopes that are no longer in the current fleet and keeps rows configured for indefinite retention.

- **Vehicle history can record readings without a battery percentage.** Connectivity, cabin
  temperature and software versions are saved when reported, including on combustion Volvos.

- **Home Assistant works behind a reverse-proxy path.** REST and WebSocket requests retain
  the configured path, and sparse history does not mix readings between sensors. Remote
  addresses default to HTTPS, and Settings warns when an explicit HTTP connection is used.

- **Starting climate from the menu bar uses saved heating preferences.** The right-click menu
  passes the configured seat and steering-wheel levels to vehicles that support those controls.

- **Fixed charging planner test expectations.** The tests now match mixed-price averages and
  exercise the one-time market-country migration used at startup.

- **Polestar sign-in supports the Keycloak page now used by Polestar ID.** Hisingen reads the
  page's login action and submits account credentials there while retaining the legacy
  PingFederate flow for older sign-in pages. Invalid passwords still get the credential error,
  and added verification steps open the existing interactive sign-in fallback.

- **Schema parity checks no longer mistake a database qualifier for a table.** The source scan
  recognizes qualified table names and skips dynamically interpolated restore targets.

- **A name that fits more than one car in the garage is refused as ambiguous, not as unknown.** Shortcuts,
  the Focus filter and the CLI look up every car from the same brand, so "Blue Volvo" and "Red Volvo"
  resolve while a bare "Volvo" no longer answers "No vehicle in Hisingen matches that name or VIN."
  It says that more than one vehicle matches and asks for the full VIN; a unique nickname or the
  full VIN still resolves to one car.

- **Migration backups now include committed SQLite write-ahead log data.** The database guard uses SQLite's online backup API instead of copying only the main database file.

- **Fixed the UI discipline check on Windows.** The check now uses the same relative path separators on every platform.

- **Car shows Volvo brake-pad warnings consistently.** An OK reading appears as Normal, and Low
  stays marked as a warning when other health readings are unavailable.

- **Widget builds no longer warn about their view family type.** The widget view directly imports
  WidgetKit for its environment-backed family property.

- **The saved interface language now selects app resources and page formatting.** Restart Hisingen after changing the language; the saved choice is applied before resource loading on the next launch.

- **Unattended routines and rules pass the same gates as manual commands.** Routine steps need the automation opt-in and their capability, security-sensitive commands are never sent unattended, and a scheduled rule fires once per day even after a relaunch.

- **Stored Windows automations evaluate against the reader's local day.** A wall-clock schedule no longer shifts with the UTC offset, and a fired rule is stamped with the local date.

- **Preserved Windows automation claims across restarts.** An action with an unknown outcome keeps its claim, and a scheduled action keeps the same claim if its retry window crosses midnight.

- **Unattended automation rule storage now exists on Windows.** A SQLite store keeps all four trigger shapes with a strict, fail-closed decoder, and a default-off, non-transferable opt-in gates evaluation. Rules that are actually sent close their fired day so a relaunch cannot repeat them. The store is persist-only until capability population and a rule UI exist, so no rule can dispatch from the app today.

- **Windows automation uses the selected car's current command permissions.** Rules are evaluated only with fresh capabilities and a matching grant, and a vehicle switch rebinds the command host.

- **Kept Windows automation claims through midnight and uncertain delivery.** A scheduled action cannot be replayed when a restart crosses midnight or its previous delivery could not be determined.

- **Windows refresh follows vehicle availability.** Reported unavailable or stale availability slows idle polling, while charging and climate retain their active cadence.

- **Fixed Windows Polestar command sign-in when the redirect address has no path.** The callback accepts the root slash added by URI parsing while still checking the registered address.

- **Windows shows the reported 12 V battery warning.** The warning remains visible when lamp diagnostics are unavailable.

- **Car can open the reported parking spot on a map without storing location history.** The overview uses reported battery capacity when usable capacity is missing.

- **Car uses the saved usable battery capacity.** The vehicle specification entered in Settings appears in the overview even when the provider supplies no usable capacity.

- **Car combines the odometer and trip readings in one card.** When the trip service omits the odometer, the card uses the available telemetry reading and applies the saved distance unit to trip distances and average speeds.

- **Corrected the Windows charge-port fixture.** The expected side now matches the provider ordinal and the macOS decoder.

- **Overlapping charging session imports no longer double-count energy.** Two sessions from the same charger are one event when their time ranges overlap, not only when they match exactly. The kept record is the measured one when available, then the confirmed one, then the more complete session; an estimate never replaces a measured record, and sessions from different chargers stay independent.

- **Traditional Chinese no longer shows Simplified Chinese.** Traditional-script tags keep a distinct `zh-Hant` identity while Simplified tags still resolve to Simplified Chinese; the bare Norwegian tag `no` resolves to Bokmål.

- **CLI commands validate positional values and normalize the charge-target alias.** Every command declares its positional parameter names; too few or too many values are refused with an explicit message. The `soc` alias is mapped to `percent` for charge-target cases so the shared parameter schema accepts it.

- **Windows refresh follows active climate control.** The scheduler uses the active cadence when the vehicle reports that climate is running.

- **Windows command cards stop saying "not confirmed" after the car confirms.** Charge limit,
  current limit, window, air cleaning and charge-now commands can now be confirmed from the car's
  readings. A card's message clears on confirmation, changes if the five-minute window closes
  without proof, and no longer promises confirmation for commands the car cannot prove. The
  command receipt database is upgraded to store the requested limit; older builds cannot open it
  afterwards.

- **Windows remote commands now keep checking the car until the requested state is visible.** Observable commands poll after delivery and stop when fresh telemetry confirms the change or
  the five-minute confirmation window closes; commands without a proving reading remain
  acknowledgement-only.

- **Remote-command confirmation now names the command and the vehicle.** Windows Hello prompts use a localized message with the command name and only the last four VIN characters, and a confirmation must complete within 120 seconds. Cancellation, timeout and failure never count as verified.

- **Windows rechecks remote command permissions after owner confirmation.** Changing cars during a send preserves its receipt, and a cancellation after dispatch reports that the command may have reached the car.

- **Windows remote commands, CLI, automation and notifications now share one authority.** A provider command sink and a Windows Hello verifier bound to the main window are passed on each dispatch; quick-control taps reach that path, `cli`/`send` launches construct the command-line dispatcher when a car is already selected, automation binds to the selected car on the same path, and refresh posts only real offline or alarm banners. A fail-closed Home Assistant client is constructed behind a production HTTP/websocket transport. Every vendor write still refuses explicitly until real endpoints exist, and a fresh launch has no selected car to dispatch into.

- **Location, timer and on/off values from the command line reach the vehicle command.** Commands that need a location or timer identifier are refused when it is missing, and the optimised-charging and inactive-timer switches are sent explicitly.

- **A command that timed out after the send began is no longer reported as not sent.** It now reads as an unknown outcome, cannot be re-sent for the receipt window, and can still be confirmed by a later observation. Undo closes thirty seconds after delivery.

- **Diagnostics mask VINs and CSV exports stop spreadsheet formulas.** Startup diagnostics now mask 17-character VINs, and CSV and tab-separated exports prefix cells that start with `=`, `+`, `-`, `@`, tab or CR with a single quote, so a value cannot run as a formula when opened.

- **Windows Diagnostics shows the provider retry delay.** A Volvo rate limit remains visible even when the app has to show cached readings.

- **Saved clock and distance preferences now update Windows readouts.** The clock choice applies to Plan, Car and Log; distance units apply to Now range and Log trip distances.

- **Windows Settings no longer promises to erase history on sign-out.** The unavailable switch now explains that saved history remains until account-wide erasure is implemented.

- **The charging planner now handles negative night rates and mismatched time zones like the macOS app.** A supplied negative night price is clamped to zero instead of being discarded, preserving the night window, and the fixed-series horizon uses absolute hours across a Stockholm clock change. Three test expectations that assumed wall-clock rather than absolute-hour semantics were corrected against the source algorithm.

- **The Windows floating charging panel setting now takes effect immediately.** Turning it on or off updates the panel while the car is charging.

- **Fixed duplicate generated XAML source warnings during Windows CI formatting.** The formatter checks the project without re-adding WinUI's generated sources.

- **Windows formatting checks no longer depend on the host's default line endings.** The C# formatter
  now uses the repository's LF line endings on every platform.

- **Garage can hide a car from the Windows vehicle selectors.** Hidden cars stay in Garage for restoration. If you hide the active car, Hisingen selects another visible car or clears the selection.

- **Windows uses Garage nicknames and per-car themes.** A saved nickname appears across vehicle selectors and the tray. Selecting a car applies its shipped or custom theme, with the app theme as the fallback.

- **Reconnect opens sign-in from the Windows Garage.** The app fills in the provider and account from the selected car, along with the VIN for Polestar.

- **Windows resumes interrupted vehicle history erases at startup.** Recovery also checks disconnected vehicle scopes and runs independently of trip-history cleanup.

- **Windows history retention and location erase now follow each kind's own horizon and remove coordinates everywhere.** Each history kind is pruned by its own retention age, and location-bearing history uses the location horizon instead of the longest one. Erasing location data also scrubs coordinates from history payloads, not only trip samples. Trip erases interrupted by a restart resume at startup, so recording is no longer stopped for that car. Pruning and erasing compact the database files, and migration backups include rows still in the write-ahead log.

- **Windows no longer refuses to open its own history database on the second launch.** The startup guard still expected schema version 2 after `VehicleHistoryStore` moved to version 3, so the guard quarantined the app's data path and Log stayed unavailable. The guard now uses the store's current schema version, and existing version-3 databases open without being backed up or discarded.

- **Windows refuses plain http Home Assistant addresses outside this computer.** The access token is sent as a bearer header, so an http address on the local network would expose it unencrypted. Use https for any Home Assistant host other than localhost, 127.0.0.1 or ::1.

- **Home Assistant setup and charger discovery are implemented as a library seam on Windows.** The session host validates an address and token on a fresh client, discovers chargers, and publishes only after both succeed; a failure drops the transport and any stored grant. Until an app surface supplies an address and token, the host stays unconfigured and opens no socket.

- **Windows Plan shows the full Home Charger card.** Its controls use the same verified charger action path as Now, and Now follows the saved summary or full presentation.

- **Windows checks each Home Assistant measurement’s timestamp.** A fresh charger status cannot make old power, energy or current-limit readings appear live.

- **Times and schedules follow the home time zone on Windows.** Times were shown and scheduled in UTC, so Swedish users saw them one or two hours off. Start times, departures and report weeks and months now use the local clock across daylight saving changes.

- **Windows jump list shortcuts work after a cold launch.** Refresh and switch-car shortcuts wait for saved accounts to finish loading.

- **Windows jump list updates now balance COM initialization.** Repeated refreshes no longer leave an extra initialization on an already initialized thread.

- **The Windows app no longer crashes during startup while building the jump list.** The hand-declared `IObjectCollection` inherited `IObjectArray`, which gave the CLR a vtable that did not match `shobjidl`; `AddObject` called the wrong native slot and raised an uncatchable access violation just before the first window was presented. The interface now declares all six methods flat, so a fresh launch reaches the tray and window normally.

- **Windows shows the real car data and Log no longer closes the app.** Code string lookups
  no longer throw for dotted names, and history charts draw after layout. Car shows model year,
  registration, factory code, build week, odometer and service interval when reported. Now shows
  the car's own report time, and Polestar charging time and service warnings are read. A studio
  render is fetched when `POLESTAR_IMAGE_API_KEY` is set. A car without planner figures is no
  longer shown as a Plan error.

- **Windows settings, tab and accessibility labels now carry real translations where macOS has them.** All 15 locales share one 911-key resource set generated from the macOS catalogs; bare Norwegian resolves to Bokmål and Traditional Chinese no longer collapses to Simplified. A startup coverage check reports missing shell keys without blocking launch or logging the strings themselves.

- **Escaped line breaks in diagnostics are no longer swallowed by secret redaction.** A password or token followed by a newline keeps the visible `\\n` marker instead of having the rest of the line masked, while each entry stays on one disk line.

- **The Windows low-battery notice uses the threshold set in Settings.** Both readiness warnings and change notifications read the stored preference instead of assuming 20 percent.

- **Hardened Windows activation.** Sign-in links and notifications now route safely, commands have bounded cancellation, and each CLI launch gets an isolated reply channel with explicit uncertain outcomes.

- **Windows provider commands and sign-in now fail closed when delivery or credential persistence is uncertain.** Polestar and Volvo advertise only implemented command transports, reject malformed token lifetimes and callback data, keep read and write grants separate, block commands after an unstored grant rotation, and never echo opaque provider trailers; sign-in remains asynchronous, state-bound and replay-safe.

- **Declared all shipped Windows languages in the MSIX manifest.** Windows can identify the package's supported languages during installation.

- **The Windows app now opens a five-tab shell with native Now, Plan, Log, Car and Settings screens.** Earlier builds showed a static placeholder, and applying theme resources in the app constructor made WinUI fail fast with a stowed exception before any window appeared. The shell now composes the pages after XAML construction, keeps static fallback colours during load, and preserves single-instance redirect and Explorer recovery.

- **The Windows app no longer opens at a tiny default size.** WinUI had no explicit sizing, so the shell opened around 660x348 DIP and clipped the five tabs and their content. Native presets (compact 420x260, standard 1100x720, wide 1440x900 DIP) now resolve against the monitor work area with a 720x480 readability floor, DPI scaling, and clamping that shrinks oversized windows instead of collapsing them.

- **Quiet-hours alerts are delivered later and offline alerts stop repeating.** A banner held for quiet hours is posted when its window ends instead of being dropped, and an offline alert is not posted again while the same outage is already reported.

- **Deliver Windows notices after quiet hours.** Keep deferred banners queued for a bounded retry, and guard activation routing against concurrent delivery.

- **Windows notification settings take effect without restarting.** New and deferred notifications are evaluated against the current settings.

- **Starting Polestar climate from Now uses the saved temperature.** Windows sends the configured setpoint, including half-degree steps.

- **Windows shows vehicle readings while optional services refresh.** Charger, price, weather and command capability results update the page as they arrive, and late results from a previous vehicle selection cannot replace the current page.

- **Now shows refresh errors and loading, and every Log group says what it holds.** The Now page shows a refresh error in its empty state when no car is selected. Log filter groups without trips or charging sessions show the muted line that their group has no records on this page, instead of doing nothing.

- **Windows keeps applicable Now cards visible when a reading is missing.** Charging, fuel, weather, doors, tyres and location can show their unavailable state without presenting a zero or hiding the card.

- **Now shows failed lamps and 12 V battery warnings reported by Polestar.** The Needs attention card includes these readings when the corresponding data features are enabled.

- **Now shows the powertrain of the selected car.** Electric range and combustion readouts follow the
  car the provider reports instead of treating every car as unknown. Polestar 1 stays unknown, because
  it is not battery electric.

- **Windows Now uses the display units for range and temperature.** Parking shows its report time when available, and Polestar tyre readings include the car’s reported reference pressures.

- **Windows explains why a Now control cannot send an action.** Controls without a current command show a refresh or authorization hint.

- **The Windows onboarding sign-in button now starts a real authorization flow.** Connecting a brand calls the sign-in coordinator to issue a PKCE request, hands the URL to Windows, and shows the one-time callback state and expiry. No token is fabricated: the exchange and callback completion stay fail-closed until a provider transport is wired, and no authorization code is stored as a token.

- **Windows uses the report time of the specific lock, window, or tailgate.** A fresh report for another opening cannot confirm an action or make old state available for a state-dependent control.

- **Named the action and vehicle in Windows Hello prompts.** Risky remote actions identify what the owner is authorizing.

- **Price Perific energy by hourly use.** Calculate imported and exported consumption from cumulative register changes, and leave resets, missing readings, and long gaps unpriced.

- **Windows Plan uses local wall-clock schedules.** Displayed times and ruler marks use the same
  time zone, and calendar report bounds can follow daylight-saving changes.

- **Plan keeps the last reported Polestar schedules when a timer service fails to answer.** Global charging timers and saved-location schedules refresh independently, so a successful reply from one service no longer drops schedules from the other.

- **Windows Plan validates onboard schedules before enabling an edit.** Incomplete charging windows and invalid climate weekdays cannot be sent to the vehicle.

- **The Windows charging planner uses fresh measured wall power when available.** The selected car and its paired Home Assistant charger must both report active charging. The planner also honors the saved battery-capacity override and shows the power source used for its estimate.

- **The Windows charging planner prices only the part of each interval used.** A charge ending partway through an interval uses the matching fraction when comparing charging windows.

- **Windows charging estimates use the configured home power and electricity charges.** Swedish spot estimates apply markup, other charges, VAT and the selected price resolution. The chart includes available next-day prices, negative prices and both hours when clocks go back.

- **Windows captures the Polestar callback in its sign-in window.** If Polestar finishes the
  website login first, Hisingen retries the original authorization once in the same browser session.

- **The Windows app shows the Polestar car picture.** The build supplies the image service key from the environment or `.env.secrets`, so Now and Car can download the studio render.

- **Windows checks the final gRPC status on Polestar vehicle reads that require it.** A content frame followed by a service refusal no longer supplies vehicle readings or capabilities.

- **Polestar interactive sign-in can now be completed on Windows.** The app opens an authorization URL with the authoritative public-client scope and S256 PKCE; after signing in in the browser, the reader pastes the redirect URL back into the sign-in page. The host validates state and exchanges the code through the real provider, persisting the grant only on success. The unpackaged app cannot receive a protocol callback, so the paste is the handoff; Volvo remains unavailable until a registered client is configured.

- **Polestar headless sign-in now handles the Keycloak login page Polestar ID moved to.** The transport reads the escaped `loginAction` from the page context, posts credentials to that exact URL with its own query and `credentialId`, follows the multi-hop callback chain, and reports wrong-password and 2FA cases distinctly instead of failing with a resume-path error. Accounts requiring a one-time code still need one interactive sign-in at polestar.com first.

- **The Polestar password sign-in is no longer part of the production surface.** The mobile-client login and its live verifier are internal and reachable only from the test project.

- **Windows Polestar discovery works without a saved VIN.** The read-only provider uses the
  browser flow and VIN-scoped GraphQL telemetry, and saves each renewed refresh token.

- **Polestar reads that arrive with an unclassifiable or deadline gRPC status now yield a safe refusal.** Commands without a settled reply still keep an unknown outcome and are never reported as unsent.

- **Car and Plan share one Polestar charge-location read per refresh.** Saved locations and their schedules now come from the same reply, and Car can display a reported wake reason even when modem and signal readings are missing.

- **Windows shows Polestar software information as soon as the car reports it.** The app accepts the first reading without waiting for the provider to close the stream.

- **Windows Polestar telemetry no longer calls an unverified gRPC endpoint.** The extra request used a path that the macOS app does not use, and any failure from it discarded the GraphQL reading. Telemetry now comes from GraphQL alone, and target charge limit stays unavailable until the real gRPC client is ported.

- **A Polestar callback carrying an inert `uid` parameter is accepted.** PingFederate can append a terms subject after login; the callback authority and the paste parser now ignore that value without weakening state, code or grant binding. Duplicate keys and other unlisted parameters are still refused.

- **The electricity price field no longer shows a forced trailing zero.** Prices use the current culture's decimal separator and drop insignificant trailing zeros, so `1.5` renders as `1,5` in Swedish rather than `1,50`.

- **Missing price slots stay unknown, and Perific hour costs use the hour's own use.** A slot now lasts one nominal step, so a missing quarter-hour no longer inherits the price before it, and the planner stops charging across it. A Perific hour costs its price times the energy used in that hour, the end register minus the previous hour's register, instead of the lifetime meter reading. An hour without the previous reading, or after a meter reset, shows no cost rather than a wrong or negative one.

- **Completed Windows browser callback routing.** Volvo returns automatically to Hisingen, and the embedded Polestar sign-in checks the callback state in a private browser session.

- **Windows retains the last usable vehicle readings during an unavailable refresh.** A rate-limited Volvo endpoint also leaves readings from the other successful endpoint available.

- **Development archives publish with locked restore again.** Passing an explicit `-r` RID to
  `dotnet publish` changed the runtime identifiers of referenced projects and failed locked
  restore with NU1004. The script now lets `Hisingen.App.csproj` derive the RID from
  `-p:Platform`, so x64 and ARM64 archives build without changing the lock files.

- **Windows publishes now inherit the current macOS release version.** Build, standalone, and MSIX
  publishing read `CFBundleShortVersionString` from `Resources/Info.plist`, use `X.Y.Z.0` for Windows
  identity, and reject stale overrides or mismatched tags before creating artifacts.

- **Windows skipped history for the first reading after launch or a car switch.** The recorder
  waited for an earlier fresh reading before it would record, so readings after a stale cache were
  skipped too. Every usable reading now reaches the trip and history stores, and an opt-out or erase
  during the fetch still rejects it.

- **Windows shows a recovery window if its main window cannot open.** Retry opening the window or quit from the recovery screen.

- **Charging and climate readings keep their fast refresh cadence when availability is stale.** Only the idle cadence stretches to the asleep interval; an active charge or climate session continues to poll every two minutes.

- **Switching away from Hisingen no longer suspends vehicle refresh.** A redirected second
  launch hands off before opening the local stores.

- **Windows refresh respects Volvo's retry delay.** The app delays its next scheduled request when Volvo reports a rate limit, including when some readings succeeded.

- **Vehicle refresh continues while Windows is locked.** Charging and other vehicle notifications can still be evaluated until the system actually sleeps.

- **Windows remote controls work from the tray without opening the app.** Commands recover after provider and response-format failures, keep valid controls usable after timestamp-less legacy readings, and no longer expand the main window when launched from the tray or compact tray panel.

- **Windows rechecks onboard schedules before changing them.** Climate timer edits and deletions require a recent, complete timer reading and are refused if the reported schedule changed while the editor was open.

- **A second launch hands off before it touches your data.** Starting Hisingen while it is already running
  now passes the launch to the open window without opening, migrating, erasing or pruning the local stores.
  `cli send` also reaches the running app and prints its result and exit code in the terminal.
  A command that was sent but not confirmed exits with code 6, so scripts never retry a command that may already have run.

- **Windows account settings show which actions are available.** Sign-in uses the existing onboarding flow, and sign-out confirms the whole account instead of offering unsupported vehicle-only sign-out.

- **Windows Settings can sign out a connected account.** The account's vehicle permissions are cleared and embedded sign-in data is removed or marked for cleanup before reuse.

- **Windows refreshes planner prices after energy settings change.** Changing the price area or Tibber home requests the matching prices without waiting for another vehicle refresh.

- **Garage honors vehicle identifier redaction.** The vehicle heading and saved nickname field mask VINs when redaction is enabled.

- **Windows Settings can send a test notification.** The test respects the master switch and quiet hours without consuming a vehicle alert or scheduling a delayed test.

- **Credential-like preference keys are excluded from transfer and reset.** Saved language choices can now resolve through the Windows system locale.

- **Windows applies the saved temperature and tyre-pressure units.** Weather and other formatted temperature readings honor Celsius or Fahrenheit, while Now and Car convert measured and reference tyre pressures to kPa, bar or psi.

- **Windows Settings can export recent trips or erase the selected vehicle's history.** Exports exclude precise location and identify the recent-data limit; erasure uses the scoped history barriers.

- **Windows keeps the open Settings form intact while vehicle readings refresh.** Entered values and focus are preserved during background updates.

- **Windows applies electricity, time and distance changes when they are saved.** Updated settings refresh the displayed vehicle and planner values, and switching cars in Garage requests a refresh.

- **Settings puts remote consent and account authorization together.** After allowing commands on the PC, authorize the selected car’s account in the same panel. Settings waits for the sign-in result instead of reporting failure after ten seconds.

- **Settings shows what is blocking remote commands for the selected car.** The status distinguishes local consent, account authorization, and vehicle command discovery. Volvo permissions display the granted scopes stored for the selected account.

- **Settings reset, export and import now share one transferable-key predicate.** A macOS archive with consent, onboarding or automation keys imports its transferable values and skips the non-transferable ones instead of failing as a whole; credential-shaped keys and invalid wire values still refuse the archive. Both this build's JSON-encoded string values and older macOS plain strings are accepted, so existing settings round-trip from either source. Reset clears exactly the keys an export carries.

- **Slow Settings actions report that their outcome is pending.** The status no longer claims nothing changed when a backend request may still be running.

- **The Settings tab now loads instead of silently disappearing on Windows.** A resource entry used the bare `.HelpText` suffix on an `x:Uid`, which WinUI cannot resolve on a `ListView`; the parse exception was swallowed by shell composition, leaving four tabs. The key was renamed to the correct `.AutomationProperties.HelpText` form in all 15 locales, restoring the fifth tab.

- **Settings removes update controls that have no updater behind them.** Development builds explain their update limits without saving choices that cannot take effect.

- **Enabling new vehicle readings starts a refresh.** Turning on all vehicle data applies the choices together and requests the readings once.

- **The Windows tray icon now shows each vehicle state with its own artwork.** Every tray state had been drawn with the bundled app icon because its per-state icon files were missing. The icons load at the small size for the display scale, and the tray menu now includes Settings.

- **Windows setup and quick controls now do what they show.** The Volvo sign-in uses the authorization host that matches the app's client and asks for the read scopes, so it no longer sends an empty scope. Setup saves the chosen preset and remote-control consent when it finishes, and Skip leaves an add-account route on Now. Quick-control taps pass through the command authority and show the result on the control, including refusals such as the car maker's command service not being connected.

- **The Windows in-app sign-in browser keeps its profile under per-user local state instead of beside the executable.** A read-only install or a copied app can no longer inherit a browser session left by another directory.

- **Signing in on Windows now leads to your car.** A completed sign-in lists the account's cars, selects one and reads it, and the account is restored at the next launch. Polestar readings were requested without the car's identifier and decoded in the wrong shape, so none could appear. A sign-in that stops now says so, and the log records which pages the sign-in window visited.

- **Windows binds the sign-in browser's navigation events with typed handlers.** A WebView2 projection change now fails the build instead of silently disabling the guard that keeps the callback out of the page.

- **Windows standalone packaging no longer produces a live process with a failed shell.** The single-file publish uses isolated MSBuild intermediates, generates a PRI whose basename matches the distributed executable, smoke-tests that exact renamed EXE, and rejects resource or XAML recovery errors instead of accepting any process that stays alive. Runtime redirects, PE architecture, checksums and cross-architecture MSIX tooling are still verified.

- **The recurring Windows high-contrast subscription, title-bar region and panel-hide errors no longer fill the log.** Changes before a window is bound are observed on the next appearance probe, and an already-released window is noted once instead.

- **The tray flyout now uses the Windows acrylic material when the system allows it.** Mica stays on the main window. Battery saver and contrast themes fall back to a solid canvas, and no backdrop takes an accent tint.

- **Windows charging progress now clears when its taskbar service closes.** COM initialization is also balanced when Windows has already initialized the UI thread.

- **Keep missing Tibber slots uncovered.** Limit each received price to its 15-minute slot so planners do not stretch earlier prices across gaps.

- **The Windows tray icon shows charging only when the flyout does.** Without a current charging power it shows the plug or the car instead of the bolt, and does not claim that charging completed.

- **Windows tray commands show their actual availability.** Unsupported commands, missing grants and commands needing a value stay disabled with a reason before selection.

- **Windows tray commands use their matching remote-control permission.** Climate, charging, schedules and other actions no longer use the lock permission by mistake.

- **Vehicle cards in the Windows tray panel could be clipped by the footer.** The panel has room for the full cards and shows a scrollbar when the display has less space.

- **The Windows tray could show stale status or open on the wrong screen.** The compact panel follows the tray icon's monitor, charge and command indicators expire on time, and tray actions show their result in the main window.

- **The Windows tray now shows a distinct icon for every vehicle state.** Eight flat, native-looking ICOs cover normal, plugged-in, charging, fully-charged, climate-active, remote-operation, warning and offline; a strict domain allowlist validates the glyph key and falls back to the bundled icon for anything else. The existing click routing, Explorer recovery and thread safety are unchanged.

- **The Windows tray icon keeps the car's state when the window opens, closes or gains focus.** It no longer falls back to the resting car, and a car that is still charging no longer shows Charging complete.

- **The Windows tray now has a resolved status and a separate compact surface.** A domain resolver maps critical, remote-operation, charging, climate, connected and offline states to stable glyph and tooltip keys, and the tray icon can update its icon and tooltip in place. The expanded main window and the transient tray panel are being split into separate windows so focus, sizing and Explorer recovery behave independently.

- **The Windows tray icon shows its tooltip again after the icon changes.** Status and animation updates no longer hide the hover text.

- **Windows keeps the remote-command retry hold after restart.** The command authority restores unresolved delivery receipts for the selected vehicle, including receipts dismissed in Now.

- **Car shows Volvo paint and power when vehicle details supply them.** Windows carries the same fields as the macOS decoder into the Car overview.

- **Volvo command failures retain uncertain outcomes.** A lost or incomplete response is held against an unsafe retry, and command transports reject read-only grants.

- **Windows Volvo discovery reports sign-in and connection failures instead of showing an empty garage.** A refused, rate-limited, failed or unreadable vehicle list now stops discovery with an error, so an expired sign-in no longer looks like having no cars.

- **Windows shows Volvo low-oil warnings reported as `TOO_LOW`.** The warning reaches the same vehicle attention data as the other Volvo diagnostics.

- **Windows Volvo sign-in sessions now restore safely and distinguish discovery failures.** Cancelled or superseded browser flows cannot store late grants, stored grants refresh on restore, VINs can come from account discovery, Volvo ID tokens are revoked after local sign-out, and failed discovery is reported separately from a confirmed empty account.

- **Fixed WinUI binding warnings in Car and Tabs & Cards.** Car columns now follow the window width, and the tab card checkboxes read from each rebuilt row.

### Removed

- **Obsolete Windows planning documents were removed.** The port plan, implementation status,
  UI parity workplan and gap analysis, native Moscow ranking, Now card and Polestar command
  coverage audits, migration parity audit and settings mockup were scratch artifacts that had
  gone stale as the port progressed. The maintained feature parity, architecture, design,
  security and test strategy docs remain, and references to the deleted files were cleaned up.

### Security

- **Clearing location history now covers both local history databases.** Durable erase markers block recorder writes until both stores have scrubbed or removed their location data, and startup retries unfinished work.

- **Windows verifies the Home Assistant switch before offering charger controls.** An action requires the discovered charger sensor and a switch on the same registered device, or the matching discovered switch for integrations that use a device-specific prefix. Confirmation requires fresh switch evidence, and the retry hold survives restart.

- **Windows remote command requests enforce confirmation and parameters.** Risky commands require
  owner confirmation, an unconfirmed delivery blocks blind retries, and undo expires after 30 seconds.

- **Protect Windows credentials per user.** Use per-install entropy, preserve unreadable files for recovery, and persist refresh tokens only.

- **Windows keeps sign-in tokens through renewals and failed writes.** A renewed Polestar refresh token is stored and presented next time, including after a restart. Credentials are replaced in one step, so an interrupted write keeps the previous one, and an unreadable file is no longer deleted. A sign-in that returns no refresh token stores nothing in its place.

- **Windows startup diagnostics redact vehicle identifiers.** CSV and TSV exports escape text
  that a spreadsheet could interpret as a formula while retaining signed numeric readings.

- **Diagnostics now redact OAuth codes, verifiers and local file paths.** Authorization callback codes and code verifiers are masked in file logs, and absolute or spaced stack-source paths are replaced with a marker while line numbers and method names remain readable for support.

- **Windows binds saved Home Assistant credentials to the validated endpoint.** Failed setup leaves the current connection usable. Existing unbound credentials require reconnecting once to establish the endpoint binding.

- **Windows rejects vehicle reads started before location privacy changed.** A late response cannot put cleared coordinates back in the refresh cache, and trip recording uses the privacy revision from before the provider request.

- **Windows now durably converges local privacy cleanup across its history stores.** Location
  consent is revoked before erase, interrupted cross-store work resumes fail-closed, stale
  refreshes cannot repersist coordinates, guarded databases recover safely, retention respects
  each record kind, and settings imports are atomically descriptor-validated.

- **Hardened the Windows release transaction.** Windows releases now require exact-commit Windows CI
  proof, validate allowlisted x64 package contents and signatures, checkpoint an SPDX dependency
  inventory, and make signed MSIX/App Installer output conditional on complete production inputs
  while keeping signing keys in a separate post-build job, requiring combined macOS/Windows CI proof
  only before tagging or publication, verifying the notarized manifest before extension and enforcing
  exact default-port, architecture-scoped update-channel bytes; ARM64 publication stays blocked
  until hardware evidence exists.

- **Windows asks for Windows Hello before every risky remote command.** Turning off the require-biometrics setting no longer approves unlock, honk, engine start, software install or delete commands without a check; with the setting on, routine commands are verified too, and a change applies without a restart. A command-line request that needs confirmation is refused when no window can show the prompt.

- **Kept the Windows sign-in browser profile in local user data.** Account sign-out clears the browser session, and an interrupted cleanup is retried before the embedded browser opens again.

- **Windows pins tray and compact commands to the car shown when the control was selected.** Switching cars before dispatch cancels that action. A receipt from an in-flight send stays with its original vehicle.

- **Diagnostic redaction also masks lower-case VINs echoed by a provider.** Server-supplied refusal detail can no longer reintroduce a vehicle identifier through a case change.

- **Windows asks for permission before sharing vehicle coordinates for weather.** The option starts off in Privacy settings. Weather from Open-Meteo stays associated with the rounded location and the service’s own observation time.

## [3.0.3] - 2026-11-23

### Added

- **Departure weather advice names ice, snow and heat.** The line under the weather readout used to
  speak only of frost, rain and wind. It now warns about icy roads when the departure hour is wet
  at or below 1 °C or a freezing rain or drizzle code is forecast, and it says so even when a
  climate timer is already set, because a timer does nothing for the road. Snow is named with
  the centimetres expected, together with ice when it falls at or below 1 °C, and a departure hour at 28 °C or more suggests cooling the cabin
  where no timer covers it. The climate card gains the same heat hint. The hourly request now also
  asks Open-Meteo for snowfall and the weather code; no further request is made and the coordinates
  are still rounded to two decimals.

- **Range at the next departure.** When the car has a departure time (its own timer or a calendar
  event), a forecast for that hour, a reported range and enough trip history, the weather readout
  adds a line such as "At 07:30 (-9 °C) your trips suggest about 14% more energy per km than now.
  Range near 214 km." The difference comes from the line fitted through the car's own recorded
  trips, outside temperature against energy per km, the same line History uses to normalise
  consumption, and it scales the range the car reports. It needs 15 trips driven across at least
  8 °C, stays within the temperatures those trips covered, and says nothing for a difference under
  5%, for a line that does not rise as it gets colder, or when the weather is a last-known reading.
  It runs on the Mac and sends nothing new anywhere.

- **A heads-up before rain reaches an open window.** The rain alert only fired once rain was
  already falling at the car. The weather request now also asks Open-Meteo for the next hour and a
  half of precipitation in 15-minute steps, and the same "rain starts while windows or sunroof are
  open" setting posts a notice when at least 0.1 mm is forecast in a quarter hour within the next
  45 minutes while a window is reported open. It posts once when the forecast turns wet, stays
  quiet when rain is already falling (the existing alert covers that) and expires with the
  forecast, so an old reading never raises it. The request keeps the same two-decimal coordinates.

- **Outdoor air quality in the weather readout.** With Vehicle Weather on, the readout shows the
  European Air Quality Index and its band (good, fair, moderate, poor, very poor, extremely poor)
  for the car's position, from Open-Meteo's air-quality service. It is a model value for the car's
  grid cell, not a measurement, so it is kept apart from the cabin sensors and the car's own
  outdoor particulate reading. The request sends the same two-decimal coordinates as the weather
  request, is covered by the same setting, and is remembered in memory for 30 minutes. The readout
  credits CAMS and Open-Meteo under the figure, as the data's licence requires.

- **A cold-weather note on the tyre card.** With Vehicle Weather on and a current reading, a line
  under the tyre header appears when the air is 10 °C or more from 20 °C and the car reports tyre
  pressures. It says how far the readings sit below (cold) or above (heat) their value at 20 °C,
  worked out from gas-law scaling of the absolute pressure, so a freezing morning explains four
  slightly low readings. Every tyre moves together, which is what separates it from a leak. Cars
  that report only a warning level per tyre show nothing, and last-known weather is never used.
  Nothing new is requested or stored.

- **Solar forecast chart you can point at.** The Charging Planner's solar line is now hourly
  bars on the same clock as the price chart, with hour and weekday labels, a W/m² axis from zero,
  the planned charging window shaded and Now marked. Hover or drag over it for the hour's range
  and radiation, as on the price chart. Today's and tomorrow's total radiation sit under it in
  kWh/m² (still radiation, not panel output), and a day with a missing hour shows no total.

- **Pick where the forecast is drawn.** A menu on the solar line chooses between the car's
  position and any saved charge location with coordinates, so a car parked at work still shows
  the sun over the place it will charge. The choice is kept in Settings data on this Mac only.

- **Optional output estimate from your own panels.** Settings, Charging Planner, Solar panels
  takes an array size in kWp, a tilt and a direction. With a size entered, the solar forecast also
  asks Open-Meteo for the radiation on a plane at that tilt and direction, shows an estimated kW
  for each hour you point at, and adds an estimated kWh for today and tomorrow. The estimate is
  size × tilted radiation × 80% system efficiency, and every figure is labelled as an estimate.
  Only the tilt and direction are sent; the size stays on this Mac and is not part of a settings
  archive. With no size, nothing changes and the forecast stays radiation only.

- **How much of the planned charge your panels could cover.** With panels entered in Settings,
  the solar line says what share of the planned charge their estimated output could supply during
  the planned window, for example "about 40% of this charge, before other loads". Each hour counts
  at most the charger's power and the rest of the house is not subtracted, so it is an upper bound
  and says so. The line is left out when the forecast does not cover the whole window or an hour
  lacks a figure. It never moves the window: the plan is still chosen on price alone, because what
  you would earn for energy you do not use is not something Hisingen knows.

- **The line says why it is missing.** With Vehicle Weather off, no car position, or no answer
  from Open-Meteo, the planner shows one line naming the reason instead of leaving a gap.

### Changed

- **Inactive issues close after 30 days.** A daily workflow labels an issue `stale` and comments
  after 23 days without activity, then closes it as not planned a week later. A reply removes the
  label and restarts the count. Issues labelled `help wanted` or `good first issue`, and issues
  with an assignee or a milestone, are skipped, and pull requests are not touched.

- **The forecast outlook reaches the end of tomorrow.** It runs through tomorrow, the last day the
  price chart ever shows (the price chart reaches it once tomorrow's prices are published, about
  14:15), instead of 24 hours from now, and starts with the hour running now.

- **A failed refresh keeps the last forecast.** If Open-Meteo fails after a good answer, the
  previous forecast stays on screen for up to six hours (retried every five minutes) instead of
  the line disappearing. It is held in memory only and never written to disk.

- **The peak names its hour.** Open-Meteo reports the mean of the hour that ended at each
  timestamp, so the peak now reads as a range such as 11:00–12:00, not the end of that hour.
  Times are shown on the forecast place's clock, with the zone named when it differs from this
  Mac's.

- **Documentation covers the grid tariff, supported countries and the services Hisingen
  contacts.** Home charging gains a "What works where" table for chargers, prices, the planner,
  grid tariff and live grid carbon by country, plus sections on the grid tariff (Sweden, Norway,
  Denmark, Germany and the Netherlands, with the Vattenfall and Elvia presets), idle and overstay
  fees, and the price threshold alert. The planner paragraph now says a connected Tibber home
  works in any country, which the app already did and the page denied. The privacy pages list
  every charger, price and carbon host with what it receives, and the export notes mention the
  XLSX workbook and GPX tracks.

- **The architecture, security and developer docs describe home charging.** A new architecture
  page covers the charger sources, the vendor-cloud provider seam, the polling intervals and the
  command loop. Keychain lists every charger, Tibber, Perific, Home Assistant and Electricity Maps
  item, the retention page covers imported sessions and the spot-price cache, and the persistence
  page covers the price tables and the Home Charging keys. The threat model and security overview
  say that a Home Assistant address entered as `http` sends its token unencrypted, which the
  overview's "every request is HTTPS" line had left out. New pages cover the chargers and prices
  API and how to add a charger source, and remote controls, troubleshooting, the glossary and the
  product tour gain home-charging entries.

### Fixed

- **Forecast hours could be an hour off across a daylight-saving change.** The answer used one
  UTC offset for both days, so the hours after a clock change were shifted. Hours are now read as
  exact epoch seconds. An answer that arrived as text, or without a zone, is no longer guessed
  at.

- **A release whose CI was already proven built the app and then published nothing.** The
  release workflow skips its own test job when CI is green for the tagged commit, and only the
  build job allowed for that. Notarize, publish, the Homebrew cask, the Pages deploy and the
  appcast seed sync used the default condition, which also needs every job behind them to have
  succeeded, so v3.0.2 spent 46 minutes building and then skipped all five. Each of them now
  states its own condition on the jobs it directly needs, and a release pipeline test fails when
  a job behind a conditional job leaves the condition out.

- **The Elvia day rate never applied.** The Norwegian preset listed no months for its day window, so
  the app read the tariff as flat and charged the night rate of 31.4 øre/kWh around the clock. It
  now lists every month: weekdays from 06:00 to 22:00 cost 46.4 øre/kWh and nights and weekends
  31.4 øre/kWh, as on the invoice. An Elvia tariff saved by an earlier build is repaired when it is
  read, so the setting does not need to be chosen again.

- **Climate stayed on "Starting" while the car charged.** With the live stream connected, the
  next refresh was the 30-minute drift check, and the stream carries battery and charging
  readings only. A climate started on a charging car therefore kept its first "Starting" frame,
  with no countdown, until that check ran. A running climate session now keeps the two-minute
  refresh while the stream is open.

- **`make app` no longer fails when another build compiles the widget first.** Reading the
  App Intents compile command needs a build that actually compiles the module. When a second
  build in the same checkout compiled it between the script's touch and its own build, SwiftPM
  printed nothing and the step stopped with "no HisingenWidget module compile command found".
  The script now touches and builds once more before giving up, and the final error says another
  build may be compiling the module.

- **A command for a car that was already loading could wait 30 seconds and then be refused.**
  A Shortcut, deep link or notification action that names a vehicle waits until that vehicle is
  selected and its first reading applied. Only a vehicle switch woke that wait. A poll already
  in flight, or a switch to the other brand's account (which starts a session rather than a
  selection), never did, so the command sat out its 30-second timeout and answered "The target
  vehicle could not be loaded" although the data had arrived in seconds. Every refresh, session
  start and failure now settles the wait, and a car that nothing can load is reported at once.
- **A second Volvo sign-in could crash the app minutes after the first one finished.** Each
  browser hand-off arms a five-minute timeout. That timer checked only that some sign-in was
  waiting, not that it was the one it had been armed for, so a sign-in started after the first
  had finished could be found waiting when the old timer fired. The old timer then resumed its
  finished sign-in a second time, which stops the app, and left the new one waiting for good.
  The timeout now ends only the round trip that armed it.

- **Starting a Polestar command sign-in again could close the new one at once.** Starting over
  cancels the earlier sign-in sheet, and macOS reports that cancellation back a moment later. By
  then the new sheet was open, and the app took the report for the new sheet being dismissed and
  cancelled it, which looked like a browser that opens and shuts down. A report now counts only
  for the sign-in it was started for. When the sheet cannot be shown and the sign-in falls back
  to the default browser, that hand-off also gets the five-minute timeout, where before it could
  wait for a redirect that never came.
- **A charger connection could stay open after Home Charging was stopped or reconnected.** The
  live Home Assistant socket takes a network round trip to open. If the connection was stopped,
  or reconnected after a wake, while that was in progress, the finished socket was installed
  anyway: after a stop it stayed connected with nobody reading it, and after a reconnect it
  replaced the newer socket and left that one open. A socket now belongs to the run that asked
  for it and is closed when that run has been retired.

- **Two NexBlue chargers could sign each other out.** Every NexBlue login in the app shares one
  refresh token, and each use of it replaces it. The background read of a second charger and the
  main connection each refreshed on their own schedule, and when two refreshes overlapped the
  second one found the token already replaced and treated it as a rejected login. That stopped the
  main connection with "sign in again" although the account was fine. Refreshes now run one after
  another, each from the token the last one stored, and a refresh that finds a newer token stored
  keeps it instead of failing.
- **Stopping the live stream could still reset the refresh timer.** Stopping the stream ends it,
  and a stream that ends looks like a dropped connection. The stopped run went on to report that
  drop: it counted a disconnect that never happened and told the refresh coordinator, which
  re-armed its poll timer over whatever the coordinator had armed after stopping, for example a
  retry after an error or a command-confirmation poll. A stopped run now reports nothing.
- **A signed-out car's pictures could come back after the erase.** Car renders are written to the
  database on a background queue. A picture saved just before a sign-out or "Erase local vehicle
  data" could land after the erase had deleted that car's rows, and a read that was already
  fetching a row could put the deleted picture back into memory. The erase now waits behind every
  write already queued, and a write or read that began before an erase is dropped instead of
  restoring what the erase removed.
- **A vehicle switch at launch could switch off account-change detection.** At launch the app reads
  the signed-in account's email in the background, so a later sign-in with a different account can
  clear the old account's data. That read was discarded whenever the refresh coordinator had
  moved on in the meantime, and a vehicle switch or a network change is enough to move it. The
  email then stayed empty for the whole session and the old account's data was kept. The read is
  now dropped only when a sign-out or new credentials have set the email themselves.
- **A refresh that waited on another refresh could report a cancellation for a grant that
  worked.** Callers that arrive while a token grant is in flight share it. One that resumed after
  a newer grant had also landed no longer found its own grant in the record of applied ones and
  was told it had been cancelled, which showed as a failed refresh on a healthy session. The
  lifecycle now remembers the last eight applied grants. In the same area, a charger sign-in
  cancelled by a sign-out could clear the sign-in a newer request had started, letting a third
  request start a second one; each sign-in now clears only itself.
- **The background garage scan could keep a request running next to a command.** The scan checks
  whether a command, a refresh or a vehicle switch is under way before it asks about each car, but
  one of those could start while that request was on the wire, so the two ran together and the
  scan's answer was thrown away afterwards. The request now yields: it is cancelled as soon as
  interactive work starts, and the pass ends there.

### Screenshots

Screenshots use sample vehicle data.

![Ambient Conditions popover with the departure line reading Icy roads possible at 07:30 (-1 °C)](assets/screenshots/3.0.3/weather-icy-roads.png)

![Ambient Conditions popover with the departure line reading Snow and icy roads possible at 07:30 (0.8 cm)](assets/screenshots/3.0.3/weather-snow.png)

![Ambient Conditions popover with the departure line reading Hot forecast at 07:30 (31 °C), a climate timer would cool the cabin](assets/screenshots/3.0.3/weather-heat.png)

![Ambient Conditions popover with an Air Quality row reading Fair, 32, the CAMS credit, a frost line, and the range line: your trips suggest about 29% more energy per km, range near 233 km](assets/screenshots/3.0.3/weather-range-and-air.png)

![Tire Pressure card with a line saying tyres read lower in the cold, about 38 kPa below their value at 20 °C](assets/screenshots/3.0.3/tyres-cold.png)

## [3.0.2] - 2026-11-21

### Added

- **Idle and overstay fees, and price threshold alerts.** A charging session that stays plugged in
  after it finishes can now carry its own fee line in History. Rules are set per charger or per
  location in Settings, Electricity, with a grace period and a per-hour or per-minute rate. The fee
  is shown only where the paired charger recorded the session running past the charge's end, so a
  session without that record keeps no fee rather than an assumed one. The fee is a separate line
  and is never folded into the energy cost, which still comes from the rate policy.

  A new price threshold alert posts once when the current or next hour's price rises above a level
  the reader sets, then stays quiet for a configurable period so a volatile quarter-hour series
  cannot fill the notification list. It compares the price after the reader's rate policy, and it
  posts nothing at all when the series is missing or does not cover the hour in question.

- **GPX and XLSX exports.** The History export menu now offers an XLSX workbook beside every CSV
  entry and a GPX track file for trips. The workbook carries the CSV's rows on a data sheet with
  real numeric cells, so a spreadsheet can sum energy, distance, duration and cost without
  re-typing them, plus a summary sheet with the dataset, vehicle, scope, row count, rows with
  coordinates and totals for columns every row carries. GPX 1.1 writes one track segment per trip
  with a recorded start or end position; a trip with no position produces no track at all rather
  than a point at 0,0, and a trip with only one recorded end keeps that single point.

- **A command line for remote commands.** `hisingen cli vehicles` lists every vehicle this Mac
  knows, which one is selected, how old its reading is and what each command's capability gate
  answer is, with the gate's own sentence for anything blocked. `hisingen cli send` sends one
  command to one vehicle through the same gate, confirmation, provider, audit and receipt path as
  the app, the deep links and the Shortcuts intents; `--confirm` answers the confirmation the app
  would ask for, `--json` prints one object for scripting, and a refusal exits non-zero with the
  app's own wording. See [the command line](docs/remote-controls.md#command-line).

- A **Norway grid-tariff preset** for Elvia: day 46.40 and night 31.40 øre per kWh, weekdays
  06–22 as the day window, with VAT, elavgift and Enova included exactly as on the invoice.
  Research into the other three markets says they cannot be expressed by this model at all — Denmark
  needs three periods and seasonal rates, Germany has no national tariff, and the Netherlands bills
  capacity rather than energy — so those keep custom entry and the existing notice.

- **The Charging Planner stops at the end of its cheap window.** When auto-start sends the
  charge-now override, the window's end is recorded at that moment. If the car is still charging
  when the window closes, Hisingen resumes the charging schedule instead of letting the override
  run on to the charge limit in the next, more expensive hours. The window's end stays fixed even
  when a slower-than-planned charge would otherwise push a recomputed plan past it.

- **Opt-in sleep prevention for the Charging Planner.** A new toggle in the planner's automation
  settings keeps the Mac from going to idle sleep while a planned window is waiting or running,
  so the minute tick can send the start and the stop. It is off by default, only applies while
  Auto-Start Charging in the Window is on, and the UI says plainly that Hisingen cannot wake a Mac
  that is already asleep — scheduling a wake needs root and a privileged helper, which this app
  does not ship.

- **Multiple accounts per brand.** Accounts now have their own record and exported Keychain
  credential bundle, so two Polestar accounts can be added and switched without re-entering the
  other's session. The active account keeps the existing fixed Keychain slots, which means every
  provider and sign-out path continues to read one account at a time; switching swaps the
  bundles. Existing single-account installs migrate to their first account without a Keychain
  prompt and without touching the stored session.

- **Demo mode.** A local sample Polestar renders every tab with no provider session, no garage
  scan, no price or charger traffic, and no remote commands sent. Settings → Accounts carries
  the switch and says a relaunch applies it.

- **Real Control Center actions.** Unlock, Honk and Flash, Charge Now and Start Cabin
  Pre-Cleaning are now controls that dispatch through Hisingen's shared intents. Each one opens
  the app and runs in its process, so the command takes the same capability gate, confirmation
  and audit path as the Controls tab, and a refusal is shown instead of disappearing. Lock and
  Start Climate keep their existing `hisingen://` URL launchers, so those routes and their tests
  still work. All six controls are macOS 26 or later.

- **Interactive widget buttons.** The vehicle status widget now carries lock, unlock, start
  climate and refresh in a square action row under the data, when a snapshot names a car. Each
  button is an App Intent that opens Hisingen and runs in the app process, so it takes the same
  vehicle resolution, capability gate, confirmation and audit path as the Controls tab instead
  of a side channel. A refused command returns the gate's sentence, which the intent presents
  as a dialog while the app files its normal result banner.

- **Shared intents target.** The widget extension and the app now link `HisingenIntents`, a small
  target holding the widget-facing App Intent types and the command router the app registers at
  launch. An extension cannot link the app executable, so the intent types could not live in the
  app; each intent runs with `openAppWhenRun` in the app, through the same capability gates,
  confirmation and audit path as the panel. The extension's own `Metadata.appintents` is built by
  folding that module in as a static dependency and installed in `HisingenWidget.appex`, so
  interactive widget buttons and real Control Center actions have something to resolve. No button
  uses the intents yet — this is the platform for that change.

- Accessibility pass for VoiceOver and keyboard use. Every History, diagnostics and price chart
  now exposes the chart rotor as well as its spoken summary, including the ones whose X axis is
  minutes, temperature or an hour of day. The Now charge and current limit cards answer the
  standard increment and decrement gestures (increment matches the card's press, decrement steps
  back), joined by the heating steppers and live charging curve that already did. The panel and
  Settings declare focus sections in the order they are drawn, so Tab moves through the tab bar,
  the cards and the footer rather than jumping around, and the sidebar and destination column
  keep their listed order. Chart motion resolves through Reduce Motion.

- The menu bar's right-click menu gains **Timers**, **Software Updates** and **Charge Locations**.
  A reported charging window or cabin timer can be paused and resumed, an update the car has
  already downloaded can be installed now or scheduled for two, eight or twelve hours, a
  scheduled installation can be cancelled, the car's current position can be saved as a charge
  location, and optimised charging can be switched at a saved location. Every row is built from
  the same capability gate as the Controls tab, so it is dimmed with that gate's reason instead
  of failing after the click, and the rows are reachable with the keyboard and through the
  VoiceOver Actions rotor. Values that need typing or a slider stay in the Controls tab.

- **A second charger.** An install can now hold two pairings: pair another charger from Settings →
  Home Charging → Add another charger. Both are listed with their own vehicle, saved location, last
  reading and plan record; one holds the live connection (the other keeps its last reading, aged,
  and is read every few minutes), selecting a row switches the connection, and the charging card
  follows the car — it shows the charger at that car's saved location and its commands switch to
  that charger first. An existing single pairing loads unchanged; its stored value is read as a list
  of one and the per-charger plan record is adopted by the charger that wrote it.

- **Reports.** History gains a **Period Report** card: pick a week or a month (and step back through
  past windows) and read distance, energy, trip cost, charging cost, the maintenance log and
  depreciation, then copy or export it as text. Trip costs are distance × the consumption the car
  reported × your electricity rate — the same rate policy the charging figures use, with the fixed
  tariff named when no market series covers the window. Maintenance entries are your own local log
  (date, kind, what was done, odometer, cost). Depreciation is arithmetic on the purchase price,
  purchase date and annual decline you enter, and the report prints that assumption instead of
  estimating a market value. An opt-in **Recurring Report** (Settings → Automations) posts one
  banner per completed week or month with the same figures.

- **Automations.** Settings → Automations gains scheduled actions, arrival and departure triggers,
  and a one-tap broadcast to every configured vehicle. A scheduled action runs once per occurrence
  on the days you pick, catches up a tick that lands late, and skips rather than replays a schedule
  missed by hours. Arrival and departure triggers compare the position Hisingen already reads from
  the car with the saved charge locations, so no Location Services permission is asked for. Every
  unattended send crosses one queue, so two triggers firing together do not collide, and a repeat
  inside a per-command cooldown is refused with the wait in the message. Only actions that need no
  confirmation can be scheduled or triggered; everything else stays a deliberate tap.

- **Volvo endpoint evidence.** Seven sanitized fixtures now prove the decoding of every Volvo
  GET resource the adapter calls: engine diagnostics, brakes, warnings, engine-status, command
  accessibility, the advertised command list, and the VOC subscription. An opt-in live sweep
  walks the same inventory through `VolvoAPI`'s own decode path instead of a hand-maintained
  endpoint list that had kept four endpoints the app no longer calls and missed all seven of
  these. A test pins the fixture set and records the called endpoints that deliberately have no
  file fixture: the command POST (state-changing, covered by inline response tests), token
  revocation (no body), image CDN bytes, and the external OIDC documents.

- **Volvo access, stated honestly.** The Info tab's capability section gains a provider access
  inspector: it shows which Volvo scopes the token response granted, which requested scopes were
  refused or never asked for, and, per feature, the provider's own `status` and
  `unavailableReason` when a field came back without a value instead of a generic unavailable.
  Developer Portal (`dataPortal`) mode gains a Polestar ID fallback: a revoked grant, a spent
  daily quota or a missing credential no longer leaves every card dark, and the inspector names
  the channel, the domains it can read and any fallback that served the refresh. The entitlement
  probe and domain-support map live with the provider layer. New strings are translated in all
  14 locales.

- **Public charging sessions and a home-versus-public cost split.** The Charging Sessions card
  gains **Add Session**, which logs a charge by hand with its place (home or public), location,
  start and end time, energy, and a price as a total, a per-kWh figure, or both. A stored session
  can be edited from its context menu or the pencil in its detail card, so a public charge the car
  recorded without a price can be corrected. **Charging Trends** now shows **Home Charging** and
  **Public Charging** cost as separate lines that add up to the existing total. The place is a new
  column with an additive migration: existing rows read as home and every stored total is
  unchanged. Everything is local; no provider call is added.

- **Solar forecast and live grid carbon.** When Open-Meteo answers, the Charging Planner draws a
  solar-radiation line for the next day at the car's location and names the peak time; it is
  radiation, not panel output, and never becomes a kWh figure. A token saved under Settings →
  Electricity → Live grid carbon adds a live carbon-intensity line from Electricity Maps with the
  provider named beneath it. Without a token, or when the provider fails or returns a malformed
  body, the line is absent rather than replaced by the typed intensity; that setting still drives
  the History emissions estimate. The token lives in the macOS Keychain.

- **Home Assistant charger discovery beyond NexBlue.** With an administrator token, Hisingen now
  reads Home Assistant's device registry for the NexBlue, Easee and Zaptec integrations, groups
  each charger's entities by device, and maps its status, power, session and lifetime energy,
  current limit, cable lock and switch. A charging switch is added only when every option of the
  device's status sensor is a state Hisingen can confirm a command from; a charger with
  unrecognised states is still listed for its readings, with the switch left for manual mapping.
  Without the device list, NexBlue's entity names are still matched as before. The setup copy now
  says which chargers need the administrator token. No new vendor endpoint or write is added.

- **Home charger current limit.** A charger mapped in Home Assistant can now have its charging
  current set from the charger card: map the integration's writable `number` entity under
  Settings → Home Charging → Entities → Writable current limit, and the card shows a stepper with
  Apply. This is the only charger write beyond charge/pause, chosen because it needs no vendor API —
  the spike that checked Easee, Zaptec and NexBlue found Zaptec warns against amp overrides and the
  other two publish nothing usable. The entity is kept separate from the read-only current-limit
  sensor, because reading and writing are different entities in most integrations.

- Shortcuts covers the rest of the command surface: **tailgate open/close**, **window
  open/close**, **install/cancel software update**, **set charging timer**, **set climate timer**
  and **list saved charge locations**. Timers take `HH:MM` strings and refuse anything else with a
  message instead of guessing, and every one of these routes through the same command path,
  capability gates and vehicle resolution as the Controls tab.

- Notification banners carry **Unlock**, **Start Climate** and **View Details** next to the
  existing Lock and Mute. Unlock and climate require device authentication like every other
  command button, and they take the same capability gates as the app. Climate uses the saved
  comfort setpoint, because a banner has no room to ask for one. View Details opens the car and
  never sends anything to it.

- `hisingen://` now reaches the **timers and saved charge locations**, the last commands that had
  no link: `charge-timer/set`, `climate-timer/set`, `climate-timer/delete`, `charge-location/add`,
  `charge-location/alias`, `charge-location/amps`, `charge-location/soc`,
  `charge-location/optimised` and `charge-location/delete`. Times are `HH:MM` and weekdays accept
  numbers or names; a malformed time is refused locally with a notice rather than nudged to a
  neighbouring hour, and values are clamped to the ranges the app itself accepts. The charging
  routes stay Polestar-only, matching the in-app surface.

- **Every intent now carries copy.** Flash and honk-and-flash gained descriptions, and the charge
  target, current and engine-runtime parameters gained parameter descriptions, so Shortcuts shows
  what each field means instead of a bare title.

- The release build produces **App Intents metadata**, so Shortcuts, Siri and the Focus filter can
  finally see the app's 24 intents and 10 App Shortcut groups. SwiftPM has no setting that asks the
  compiler for the constant values the processor reads, so `make app` replays the module's own
  compile command with `-emit-const-values-path` into a throwaway directory, runs the processor, and
  installs `Metadata.appintents` in the bundle. `SKIP_APPINTENTS=1 make app` skips it, and
  `Scripts/validate-release.sh --artifacts` refuses a release whose metadata is missing or empty.

- The desktop widget has a **large** size. It is the medium layout with room to breathe — the
  same battery, range, charging and departure values the app last read, not a second model.

- Hisingen's main menu now carries **Services**, **Window** and **Help**. Text selected in a
  Settings field can be handed to another app, the Settings window gets the standard Minimize and
  Bring All to Front items, and Help opens the published help page.

- `hisingen://` links gain **`lock-reduced-guard`** and **`horn`**. The existing `honk` link stays
  an alias for honk-and-flash, so older links keep working; `horn` is the horn-only action that
  previously had no route.

- Settings → Features → Vehicle Capability Matrix now lists the **commands the vehicle reports**
  in its own command list. It is a read-only diagnostic: Hisingen still refuses anything outside
  the commands it implements, and the list is what tells us which extra ones (such as a sunroof or
  window command) a particular car actually offers.

- The API diagnostic log is now kept per vehicle instead of as one list. Each car gets its own
  log, and account-level traffic (sign-in, token grants, vehicle discovery) gets its own, so a
  busy car can no longer push another car's requests out of the 24-hour window. Settings → SQLite
  Storage & Data → Inspect Live API Log opens on the car you are looking at, switches between
  every car, All, Account, and Unknown, keeps its filters inside the chosen log, and its Clear
  button clears only what is on screen. A car that made no requests reads "No API requests
  recorded" rather than being missing. The diagnostic bundle groups `apiRequests` by the same
  partitions and adds an `apiRequestPartitions` index of counts and time windows, so a report
  from a two-car account can be read one car at a time; `schemaVersion` is now 5. The archive
  stays bounded per car (10,000 rows, 8 MB of payloads, 24 hours) and in total (30,000 rows,
  32 MB, 16 cars). The VIN never reaches the file or the export: a car is named by a truncated
  SHA-256 digest, the same opaque identifier Spotlight already uses.

- A charging session the home charger measured now shows its **Average Price** (kr/kWh) beside the
  total, **Plugged In** when the cable stayed in well beyond the charge, and **Charging Loss**: the
  charger's energy minus the battery-side energy, as a share, left out when the battery side is a
  low-confidence estimate. **Could Have Saved** appears when the session was priced per interval
  from Tibber: the same energy in the cheapest slots while the cable was in, at the car's peak
  rate, against what it cost. Those slots are shaded on the price chart, and a note counts any
  that fall outside the time the chart covers. The price chart's scrub readout gives Tibber's own
  rating of the slot (Cheap, Expensive), and an empty price chart now says why. **Selected Session
  Prices (CSV)** exports one row per price slot, and the charging-sessions export has a charger
  average-price column.

- The API request log in Settings now shows which partition an exchange belonged to, `account` or
  a vehicle digest, and the support export carries the same field. The digest is opaque, so the
  VIN still never appears in either.
- Volvo vehicle details now fill in Drive Type, Engine Power, Gross Weight and Seats on the Info
  tab, from the specifications Volvo already sent. Gross Weight shows only when the over-the-air
  weight row is absent, since both are the same figure.
- A charge target or current limit that Volvo last changed more than 30 days ago now shows "Last
  changed" with that date on the charging card. On one car the target of 100% dated from May 2025
  and the 32 A limit from July 2026, and both looked like fresh readings. A value you just sent
  shows no note.
- A desktop widget shows battery, range, charging state and the next departure in small and medium
  sizes. The app writes a snapshot into a shared App Group container after each completed
  refresh, the widget shows the reading's age and draws a placeholder when nothing is on file,
  and tapping it opens the car in Hisingen: the widget itself never sends a command. Lock and
  Start Climate controls in Control Center open Hisingen with the command ready to confirm. The
  extension is a new SwiftPM target that `make app` assembles into PlugIns and signs with its App
  Group entitlement.
- A Tibber home with a production metering point gets a **House Production** row in Log, Charging
  Trends, from the hourly production Tibber reports over the same hours; a home that reports none
  gets no row. A home with a Pulse or Watty reader gets a live house-load line on the charging
  card, and the production the stream reports while the home produces, under the same
  three-minute last-known rule as the Perific lines. A connected Perific meter keeps its house
  lines, because its HAN port sees no production. Without a reader the line stays absent and
  Settings, Electricity Supplier says **No Pulse paired**. The stream follows Tibber's documented
  subscription protocol and has not been checked against a real Pulse here.
- The service, tyre and low-battery warning cards each offer an **Add Reminder** action, and the
  plug-in alert can write its reminder automatically once you opt in under its notification row
  and grant Reminders access; the prompt never appears on its own from a background check. A
  schedule on the Plan tab offers **Add to Calendar…**, one event per schedule, kept from landing
  twice by a note Hisingen writes into the event. Hisingen never deletes the events or reminders
  it creates, because the car can remove a schedule with no local signal. Reminders and calendar
  writes stay on your Mac through EventKit and are never sent anywhere.
- The report menu on the Car tab gains **Share Vehicle Report…**, which shares the report as a PDF
  through the macOS share sheet. The PDF follows Screenshot Privacy exactly as the text report
  does: the VIN is masked, the registration and parking location left out, and the file name
  carries the model and date. Both formats come from one builder, so they cannot drift.
- The weather readout shows wind, gusts and precipitation from Open-Meteo beside the temperature,
  fetched in the same request as before, and adds one line of climate advice before a departure
  it can name when the forecast hour is cold, wet or windy. The departure is the sooner of the
  car's own timers and the calendar preconditioning schedule, and a climate timer that covers it
  keeps the line quiet. An information button names the thresholds.

- Volvo premium subscription state is read from the Energy API's `voc-subscription` endpoint and
  kept on the vehicle snapshot for diagnosis, never raised as a warning. Volvo documents the field
  as applying only to PHEV Classic vehicles, so it says nothing about a BEV: the `false` this car
  returned was not a lapse. The request is now skipped for every powertrain except plug-in hybrid,
  and the read stands itself down after a 404 instead of re-asking on every refresh.

### Changed

- The widget snapshot's wire format now has **one definition** in
  `Sources/HisingenIntents/VehicleWidgetSnapshot.swift`, compiled into both the app and the
  extension. The app's writer and the widget's reader used to carry hand-kept copies of the
  same structs, so a field could be changed on one side only; the round-trip tests still write
  with the app and read with the widget, and the files they exchange are the real ones.

- The deterministic test suite no longer reaches into state a developer already owns.
  `LocalDataEraser` takes an injectable `clearAccounts` hook beside its widget and memory-cache
  hooks, so an erase test can never block on a Keychain prompt; the default path still clears
  real accounts and is covered by `LocalDataEraserTests`. Reminder tests own a scoped defaults
  suite that removes itself, and the portal hardening suite releases the quota store it
  injects. The few inspection suites that read `PreferencesStore.shared` do so because the
  views do; that is recorded in the testing strategy instead of being hidden behind a skip.

- Market prices, the automatic rate and the **Charging Planner** now follow the selected
  electricity supplier instead of the country. A connected Tibber home is a price source in every
  market Tibber serves, and the Swedish spot series remains one when Sweden is selected. With
  neither, the planner and automatic pricing stay off and the Electricity page says what to
  connect; a saved Tibber home does not silently price a different supplier.

- **Dock Icon** (Appearance → Menu Bar) shows Hisingen in the Dock and the app switcher. The
  warning badge needed this switch: it sat in Notifications while the Dock tile it paints was
  permanently hidden by the bundle, so a reader could turn on a badge that never appeared. The
  badge row now names what it needs, the tile stays blank while the Dock icon is off, and the
  count returns the moment the icon is back.
- The Electricity Supplier card now shows the house's energy next to the connection: the last 30
  days of whole-home consumption and production by day, the twelve months up to now by month, and
  the price levels of the prices published for today and tomorrow as hours at each of Tibber's five
  levels. Days and months the meter has not reported stay out instead of reading as zero, a home
  without a production metering point shows no production, and a read that fails keeps the last
  good answer and names the reason.
- Saved charge locations now say what the backend offers at each place: the optimised
  charging mode it can run while the switch is still off, in the same words the active mode
  uses, and whether the location supports bidirectional charging when the vehicle reports it.
- Reading Freshness names the transport that answered each reading — Portal, gRPC, Live or
  Weather — whenever it is not the usual Polestar app transport, and stays silent when it is.
  In Developer Portal mode this explains a stale domain sitting next to a fresh one.
- Volvo's approved permissions are now tracked per scope instead of all-or-nothing. When Volvo
  rejects a sign-in over one unapproved scope, Hisingen first retries without `location:read` —
  the permission developer applications most often lack — so a car without location approval
  keeps remote locks, engine start, and honk/flash instead of losing every remote control. The
  token response echoes the scope set Volvo actually granted, and each control now asks about
  its own scope: a missing location approval no longer dims the lock cards or stands the
  vehicle-location read down for an hour. The Approved Volvo permissions row in Settings shows
  which of the five permissions the current session carries.

- A release now attaches only what a person downloads: `Hisingen.dmg`, `Hisingen.app.zip` and
  `SHA256SUMS`, which covers both. The duplicate `Hisingen.zip`, `release-manifest.json`, `appcast.xml`
  and `Hisingen.app.md` are no longer release assets. Sparkle's feed and its signed release notes are
  served from the Pages site, and the manifest stays in the release run's artifact. Publishing deletes
  any other asset from the draft and stops if one remains. The release body opens with the commands to
  check a download: checksum, build attestation, signature and notarization ticket. Installed copies
  keep updating, because feeds already published still point at the notes attached to their release.

- CI is faster and its gate is the real one. The release binaries now build in parallel, each on its
  own native runner, instead of one after the other behind the tests, and a documentation-only change
  skips the macOS jobs. `main` requires only `ci-required`, which covers both architectures; the
  placeholder jobs it used to require are gone. Release reuses CI's green result for the tagged commit
  instead of repeating the test suites. The ShellCheck download retries on any failure and is cached,
  Dependabot waits a week before proposing a release, CodeQL runs on pull requests only when source
  or package files change, workflows are audited with zizmor, and line coverage has a floor that can
  only rise. `check-third-party-notices.py --fix` updates pinned versions after a dependency bump.

- A release now opens a reviewable PR that syncs the checked-in `site/updates/appcast.xml`
  seed with the feed the release just published. The seed had stayed behind since 2.0.10,
  and the fallback Pages path could have served it after a rollback or a new checkout. The
  live feed itself already deploys from the release artifact and needs no merge.

- The App Intents surface resolves through `L10n` like every other part of the app: the
  intent titles and descriptions, the parameter titles, the Focus filter's display strings
  and the Shortcuts short titles read the selected interface language instead of English
  (MAINT-02). The eleven known-unkeyed literals — the Focus filter's two AppIntents strings
  plus nine sign-in and data-freshness strings — gained keys and translations in all 14
  locales and left the usage baseline, so the commit-time localization gates now run at zero
  known-unkeyed. `AppShortcuts.strings` stays parked on the `Metadata.appintents` blocker.

- Cards that have a summary and a full form now carry a **Card view** choice in Settings → Tabs &
  Cards. On Now the summary still links to the full card, but choosing **Full** draws the planner,
  home charger, departure check, doors and location cards in place, with the information their
  full form carries, so the reader no longer has to open another tab to read it. The choice
  belongs to that tab's placement: the same card can stay compact on Now and complete on a tab of
  the reader's own. A card on the tab its summary would open keeps the full form only.

- Erasing a vehicle's local data also erases its diagnostic log partition. A plain sign-out keeps
  it, because the log is the evidence for why the session ended and the 24-hour window retires it
  without help.
- The system unified log is still one stream under `io.kheirallah.hisingen`. A vehicle is request
  data, not a logging category, so the per-car narrative lives in the API diagnostic log rather
  than in a subsystem per car.

- NexBlue sessions are now priced by when their energy flowed. The session list gives only a total,
  so each session used to be priced at the average price over every hour the cable was in, idle
  hours included. The charger's hourly energy readings now place the energy in the hours that drew
  it, spread evenly within each hour, and the cost note says so. If the readings are unavailable
  or do not match the session (two sessions in one hour), the session keeps the old estimate.
  Sessions from the last 30 days, the reach of Tibber's prices, are priced again once, the first
  time the app imports after updating; the imported range shown in Settings is unchanged. On the
  one session checked, 57.2 kWh on 18 November, the total fell from 173.83 to about 165.6 kr: the
  prices were high all evening, so the idle hours moved it by about 5%.
- The 15-minute or hourly price setting now applies to Tibber's prices in session costs and in the
  price chart. It already applied to the planner and to market prices. An hourly contract is
  billed at the hour's average, as the planner already read it.
- Volvo sign-in works with Volvo's new Volvo ID system. Hisingen now ships keys for the new
  system and picks the sign-in server from the client ID: `vid-` goes to the new server, `dc-`
  to the original one, so a client ID you typed into Settings keeps working. Volvo says the
  original system stops accepting applications after 31 January 2027, a date taken from the
  community `volvo-cars-api` library because Volvo's developer portal would not load for us.
  Everyone who was signed in to Volvo has to sign in again once after updating: a session from
  the original system does not work on the new one, so Hisingen drops it without sending a
  request. On the new system, tick "Remember me" when signing in or the session ends with the
  browser login. Remote locks and locate still need the approval described in Settings.
- A new-system sign-in also asks for the connectivity and environment read scopes. Nothing reads
  them yet, because the endpoints behind them are not documented anywhere we could reach. They
  are left out of the minimal fallback, so an application not approved for them still signs in
  with vehicle data only. The navigation scope is not requested, since nothing would use it and
  it may expose destinations.
- When the saved Volvo session came from the original sign-in system, Hisingen now says "Volvo
  moved to a new sign-in system. Sign in again to keep your vehicle data." instead of the generic
  "Sign in is required.", and does not retry on its own.
- Signing out of Volvo on the new system now revokes the session at Volvo as well as deleting it
  here. The revocation is best effort and never delays sign-out. The original system has no
  revocation endpoint we could confirm, so signing out there only deletes the local session.
- Signing out no longer drops you at the login screen while another car can carry the session.
  On an account with more than one car, the active car is signed out and the next car becomes
  active; the account stays signed in, and Settings → Accounts → Garage & Fleet lists the
  signed-out car with **Bring Back**. Bring Back keeps the car's name and colour; its snapshot,
  command receipts and charging baseline were cleared because that session ended. The same
  confirmation offers **Sign Out Entire Account…** when more than one car is connected, and the
  last car falls back to another connected brand. Only when no other vehicle is registered does
  Hisingen show the login screen, with Settings closed.

- A `hisingen://` link now asks you to confirm before it sends any command, including routine ones
  such as lock, close windows, close tailgate, climate and charging. Until now only unlock, trunk,
  tailgate open, windows open, horn, engine start and software commands asked, so any app or web
  page that opened a link could close the windows or lower the charge target without a prompt.
  Commands you send from the panel, from a notification button or from Shortcuts behave as before.
- The home-charger card, its sign-in flow, the charger details and the Perific house meter no longer
  fall back to English in the other thirteen languages. The charger status and error notes, the
  pairing, import and entity-mapping controls, the circuit fuse and per-phase rows, and the house
  meter readouts were translated into da, de, es, fi, fr, it, ko, nb, nl, nn, pl, pt and zh, about
  170 strings per language, and the untranslated ratchet was re-baselined from 424/420/401/394/427/
  412/379/413/428/413/405/402/382 down to 255/251/232/225/259/243/211/244/260/244/236/233/214. The
  Circuit Blue theme name was translated where the other theme names already are; ko and zh keep
  their shipped names. Two slips in the morning's drafts were fixed (Danish "login-system" and its
  passive voice, Finnish "Kirjaudu uudelleen sisään" word order), and a Norwegian "Book service
  for %@" that had shipped as the English words now reads "Bestill service for %@". The feature
  work added seventy more keys, drafted in English and Swedish by each feature and translated
  into the thirteen other languages; every new value is listed for a native read in
  `docs/operations/l10n-native-review.md`, alongside the Swedish the owner should verify himself.
  Swedish stays with its owner: the home-charging strings that still read English in Swedish are
  listed there too. Eleven literals remain unkeyed: nine from the parallel sign-out and
  credential work, which need their Swedish from the owner, and the Focus filter's two AppIntents
  titles, which localize through the App Intents lane instead. They are recorded in a usage
  baseline that only shrinks, so the check now passes at commit time and fails only on a new
  unkeyed literal.
- The Polestar Data Portal sends the charge target's mode, Daily, Long trip or Custom, and when it
  was set; Hisingen decoded both and showed neither. The mode now sits beside the charge target,
  and its timestamp fills the slot Volvo's target date uses, so the "Last changed" note works for
  Polestar too. That note now appears wherever the two settings show: both Limit steppers, the
  Charging Controls card and the Info tab's report, with the same 30-day rule, so a months-old
  setting no longer reads as fresh on one surface only.
- Volvo's energy-capabilities response says, per car, which energy fields it can report, and
  Hisingen probed two of the ten flags it decodes. Every flag is probed now, so a field the car
  does not report hides its charging-card row instead of showing whatever happened to decode, and
  the Info capabilities sheet lists each field with the car's own answer.
- Zaptec chargers fill the Charger details list from the states Zaptec documents: voltage and
  current of each phase, cable rating, phases in use, and how the charger reaches the cloud.
  Easee adds cable rating, phase mode and connection type. Neither vendor documents a session
  start or end reason, a circuit fuse, or a named Easee phase reading, so those rows stay off and
  docs/home-charging.md lists the live checks for a real charger.
- Several Polestar readings were decoded and never shown: the main climate's running word, whether
  a timer fired the last climate start, the network and signal strength behind the bars, the air
  quality's cycle times, and the warranty status beside its dates. Each has its row now. The
  charge limit's own set time fills the current-limit "Last changed" note, and a light failure
  above the named IDs, or an air-quality field Hisingen has no wording for, is kept raw with its
  field number instead of being dropped, so a new backend field is seen rather than lost.
- Polestar's driving-journal flags were investigated and the read stays unimplemented: no public
  source documents a cloud method, and the journal is now an app in the car that emails CSV or
  XLSX exports. A research note records every candidate read path, with sources, and the
  owner-authorized capture that would settle it.
- A Focus filter intent applies the chosen vehicle and that vehicle's notification mute when a
  Focus turns on. Shortcuts and Focus cannot discover it yet, the same App Intents metadata gap
  below, so it compiles and its mapping is unit-tested but stays dormant.
- The weather advice line states its thresholds in an information button: the departure hour at
  or below 0 °C, any rain or snow, wind or gusts from 40 km/h, and a climate timer starting within
  two hours before the departure counting as cover. Tests pin those same numbers.
- Committing now runs the checks that used to fail only in review. `make hooks` installs the
  tracked pre-commit gate, which catches a string used through `L10n` with no key in the English
  table, a new unkeyed literal, a parity break and a broken documentation link. The usage check
  gained a baseline for keys that genuinely cannot be keyed yet, and that baseline refuses to
  grow, so a new literal has to be keyed rather than waived.
- When the shared test target will not compile, `sh Scripts/test-compile-check.sh` names the
  offending files and their errors in one step. SwiftPM compiles the whole target at once, so one
  half-written test file blocks every suite; the script turns that wait into a readable list,
  optionally filtered to one file.
- App Intents metadata still does not ship. A SwiftPM build produces no compiler const values,
  and the extractor says so itself before writing nothing; Shortcuts, Siri and the Focus filter
  therefore see no intents. The measurements, the reproduction and the two ways out are in
  `docs/development/app-intents-metadata.md`, and `Scripts/appintents-metadata-status.sh`
  re-checks the state in one step.
- `make ci` runs green again. The Focus filter's settings summary no longer binds a VIN it never
  reads, the test target's stale `var`, redundant `try` and deprecated EventKit `.authorized`
  checks are gone, and `Scripts/appintents-metadata-status.sh` quotes its source list.
- `THIRD_PARTY_NOTICES.md` now names `auth.volvocars.com`, which Volvo's newer sign-in uses, and
  credits Tibber's own .NET SDK for the live-measurement frame shapes Hisingen reimplements.

### Fixed

- **The Car tab no longer reads car images from the database while it draws.** Every time the
  tab's body was evaluated it asked the image store about each of the six angles, the interior
  render and the selected angle, about fifteen SQLite round trips on the main thread, and a
  render missing from memory was read back as a multi-megabyte blob. Those reads queued on the
  one shared read lock, so any History query running in the background stalled the panel. The
  tab now reads all of a vehicle's stored renders once, on a background task keyed to the
  vehicle and its latest reading, and draws from that. Nothing about a miss is remembered, so a
  render the provider downloads later still appears on the next reading. The Now and Car
  passport's fallback render uses the same background read, and a telemetry refresh that does
  not change the panel's size no longer starts a window-resize animation.

- **The App Intents metadata builds again, so Shortcuts, Siri, the Focus filter and the widget's
  buttons can find the intents.** The localization pass had turned every intent title, description,
  parameter title and shortcut title into a runtime call, `LocalizedStringResource(stringLiteral:
  L10n.text(...))`, and swapped stored constants for computed properties. The metadata processor
  reads only stored literal constants, so `make app` stopped at its first step with about a hundred
  "must be initialized with a call to its initializer or a string literal" errors. Those 112 strings
  are literals again, and they still localize because every key is in the string tables. The widget
  step also failed, because the constant extractor was not told to look at `EntityQuery` and
  `EntityStringQuery`, so the car picker's query was never recorded.

- The command confirmation alert's expiry timer no longer breaks the strict-concurrency build. It
  called `NSApp.abortModal()` from a non-isolated closure; the timer runs on the main run loop, so
  the call now asserts main-actor isolation.

- **A confirmation alert nobody sees no longer blocks every command.** The alert a deep link or a
  Shortcut raises for confirmation did not bring Hisingen to the front, so it could open behind the
  windows in use, and it stayed open indefinitely while holding the command lane: every later
  command and automation answered "busy". Hisingen now activates before the alert, and an alert
  left for two minutes counts as declined.

- **An account switch cut short no longer leaves the account signed out.** Switching accounts
  clears the brand's Keychain slots and then writes the other account's saved credentials. If
  Hisingen quit or a write failed in between, the account stayed active with empty slots, and
  switching to it again did nothing. Hisingen now restores the saved credentials at launch and when
  the active account is selected again, but only when the switch was cut short. An account that
  lost its session some other way, one the reader signed out of, and one with no saved
  credentials are left as they are. An account whose saved credentials cannot be read starts signed
  out instead of keeping the previous account's session.

- **A widget button or Shortcut no longer hangs when the app never finishes launching.** An intent
  performed while Hisingen was still starting waited for the app to install its command handler,
  with no limit. It now waits 30 seconds and then answers "Open Hisingen to send this command."

- **The charger current limit now respects the range the charger itself accepts.** The write was
  clamped to a fixed 6–32 A even though the Home Assistant `number` entity publishes its own
  minimum and maximum, so a 16 A charger was sent values it would reject. Hisingen now narrows
  the fixed range to the entity's `min` and `max` before it sends, and keeps the fixed range when
  the entity gives none or gives nonsense. The stepper on the charger card uses the same range, so
  it no longer offers values that are cut down on the way out, and the write reuses the entity the
  poll already read instead of fetching it again.

- **A scheduled or triggered climate start now uses the climate settings you saved.** The action
  a schedule or a location trigger stores carries no temperature and no seat or steering-wheel
  heating, so the car ran on its own defaults while calendar preconditioning used the saved
  settings. Both now send the saved temperature and heating levels, read from one place.

- **A history database written by a newer Hisingen is refused instead of read with the wrong
  schema.** Opening a store whose `PRAGMA user_version` is past this build's ceiling now closes
  the handle before any ledger reads it, so the app cannot show half-decoded rows or migrate a
  file it does not understand. Settings → SQLite Storage & Data says the data is untouched and
  that updating Hisingen will read it. A damaged store (one that fails `PRAGMA quick_check`, or
  is not a SQLite file at all) is moved aside with its `-wal`/`-shm` siblings and the app starts
  clean, keeping the bytes recoverable rather than disabling persistence or recreating an empty
  store over them.

- The test suite now pins the SQLite schema end to end. `VehicleDatabaseSchemaParityTests`
  compares a fresh install with a checked-in schema fixture and with a store built from the
  pre-`user_version` fixture schema, and checks every table and column the persistence layer
  writes against that upgraded store; `VehicleDatabaseOpenGuardTests` covers the downgrade
  refusal and both quarantine paths; `SparkleFeedTests` drives Sparkle's real updater against
  fixture appcasts served over loopback, for a newer version and a malformed feed.
- The **Volvo command list** behind the remote controls now has an age rule. Past fifteen minutes
  Hisingen re-reads the car's `/commands` list before using it to decide whether lock, climate,
  engine and honk/flash are offered, instead of gating on a copy that could be an hour old. A read
  that fails keeps the last known list rather than dropping it, so one failed request no longer
  makes a control the car supports look unsupported; the capability matrix says the answers may be
  out of date. The list that gates a control and the endpoint dispatch posts to also come from the
  same catalog now, so the two cannot disagree.

- A **Volvo sign-in callback** is checked against the registered scheme, host and path before its
  code is exchanged. The browser presenter resumed on any HTTPS URL and matched the callback path
  by prefix, so a crafted redirect could take the place of the genuine one; the exchange now
  applies the same rule itself instead of trusting that gate. A refused callback is named in the
  log by the component that did not match, never the query that carries the code.

- **The Charging Planner no longer drops a window on one failed send.** A start or a stop that
  the command pipeline refused, which includes a request lost to the network, ended the window for
  good: a failed stop at the window's end left the car charging into the dearer hours with no
  second try. The planner now repeats a refused start or stop on the next minute ticks, up to five
  sends, before it gives the window up, and the count starts over with each window. Both commands
  are safe to repeat.

- **A scheduled action that could not be sent is now tried again.** A Mac that woke just after the
  scheduled minute, before the car's data had loaded, lost the occurrence: the timer was set for
  the next day while the catch-up window lasted fifteen minutes. A deferred occurrence now retries
  every minute inside that window, and a failed send, including one lost to the network, is
  repeated up to three times before the occurrence is given up. Only an action that ends in the
  same state however often it runs is repeated, because a lost request may already have reached
  the car.

- **Weather requests now send the car's position rounded to two decimals.** The current-conditions
  and hourly-forecast requests to Open-Meteo carried the coordinates at full precision. Weather is
  modelled on a grid several kilometres wide, so the request now carries two decimals (about a
  kilometre) and the exact position stays out of it, as it does for the solar forecast.

- **The solar forecast no longer sends the car's exact position, and follows Vehicle Weather.**
  The Charging Planner asked Open-Meteo for radiation with the coordinates at full precision, on
  every vehicle refresh, with no setting behind it. The request now carries the position rounded to
  two decimals (about a kilometre), the answer is kept for 30 minutes, two cards asking at once
  share one request, expired locations are dropped from memory, and nothing is requested while
  Vehicle Weather is off. `PRIVACY.md` describes the solar request and the optional
  Electricity Maps carbon reading, which sends only a token and a price-zone code.

- **The planner no longer shows Swedish carbon intensity for another market, or a "kr" sign for
  another currency.** The live carbon line asked Electricity Maps for `SE-<price zone>` whatever
  the market, so a Tibber home elsewhere saw Sweden's figure beside its own plan. The line and its
  setting now appear for Sweden only. The planner's "Saves" figure and its tomorrow's-prices
  notice used a fixed "kr" and now use the currency symbol saved in Settings, like the other cost
  rows.

- Volvo's **capability probe and command dispatch** now read one table instead of two hand-written
  lists of endpoint names. A typo in either used to promise a control that failed at dispatch with
  nothing comparing them; the catalog is the single answer for which endpoint a command posts to and
  which advertised names mean the car offers it. Five tests pin the mapping, including that
  commands Volvo's public API cannot run have no endpoint.

- The **Reading Freshness** rows now name the service each value came from — the portal, the
  Polestar cloud, a live stream, or Volvo's cloud. The snapshot already recorded an observation for
  live-stream readings but never for a normal refresh, so most rows could not say where the value
  came from. An assembler now stamps its own producer, a live-stream observation keeps its more
  specific source, and a reading the refresh did not carry stays unknown instead of inheriting one.

- The **Cloud Connectivity** row now shows the reason the provider gives — "car is asleep",
  "subscription lapsed" — instead of only the status word. That reason is the part a reader can act
  on, and both providers were already sending it.

- The charging card now says what happened when **Charge Now** was sent on a provider that cannot
  report the override back, instead of going silent. The note names the action and the gap — it
  never claims the override is still active — and appears only within 12 hours of a sent start or
  stop, so it explains a recent press rather than nagging permanently.

- A **Spotlight** result now opens the car it was indexed from. The index stores a digest rather
  than a VIN, and activation used to ignore it, so two indexed cars both landed on whichever car
  was already active.

- A Volvo sign-in that falls back to **data and climate** now clears the **Approved Volvo
  permissions** state, so lock, unlock, engine start and honk/flash show as unavailable with the
  explanation the sign-in notice already gave, instead of staying enabled and failing with 403 on
  every tap. Previously only the narrowest fallback cleared it.

- A Volvo sign-in no longer requests `conve:connectivity_status` or `conve:environment`. Nothing
  reads either endpoint, and Volvo rejects the whole authorization when one requested scope is
  unapproved, so an unread scope could push a valid sign-in down a tier.

- Polestar no longer claims **remote engine start** or **lock with reduced guard**. Both used to
  read as supported — engine start fell through the Polestar model table's default branch, and a
  car reporting `lock_type` 3 advertised reduced guard — even though no invocation exists for
  either. The capability inspector and the Settings matrix now say not available, matching what
  the command catalog and transport already refused.

- Volvo no longer offers **climate timers** or **charging schedules**. Volvo's public API has
  neither a timer resource nor a schedule write, so the climate-timer button and a permanently
  dimmed Charging Controls card could only fail; the capability profile now marks both
  unavailable.

- The Polestar Info tab no longer presents the fixed panoramic glass roof as a **sunroof remote
  control**. The row reports the roof the car describes, without promising a control the app
  cannot offer.

- The car-image loader falls back to the front three-quarter or side render when the car's pool
  does not carry the requested angle. The fallback existed but was only exercised by tests, so a
  partial pool rendered no image; bytes are cached under the angle actually served.

- **Erase local data** now also removes the desktop widget's App Group snapshot. Previously only
  the sign-out path removed it, so a Settings wipe could leave the VIN, nickname, charge level and
  next departure readable by the widget.

- The widget extension is declared as an `XPC!` app extension instead of an application. Release
  validation now asserts the appex exists, is typed correctly, declares the WidgetKit extension
  point and passes a strict signature check, so a hand-assembled bundle cannot ship with a widget
  PlugInKit ignores.

- `PRIVACY.md` now matches the code: signing out clears cached snapshots, charging baselines and
  command receipts, and clears the vehicle-history database only when **Erase local history on
  sign out** is enabled (off by default).

- The desktop widget is now configurable per car. Its Edit sheet lists every car the app has
  readings for, and a widget pinned to one car keeps showing that car even when another is
  active in the app; the choice is WidgetKit-persisted per widget instance. If the chosen car
  later leaves the account, the widget falls back to the active car and says so in a line under
  its status; an unconfigured widget behaves exactly as before, following the active car. The
  car list comes from a garage snapshot the app writes beside the single-car snapshot after
  each completed refresh, in the same shared App Group container as before. The per-widget
  picker uses a `WidgetConfigurationIntent`, which resolves inside the extension process and
  so ships without the App Intents metadata a SwiftPM build cannot emit — that metadata remains
  parked for Shortcuts and Siri discovery only.

- **Energy Since Charge (estimated)** on the charging card for Volvos, whose API supplies
  the car's since-charge consumption figure but no energy total. Hisingen derives the
  missing total from that figure over the distance driven since the last completed
  charging session in its local ledger, labels the row as an estimate, and keeps it
  silent when the distance or the odometer samples make the answer untrustworthy.

- Signing out before the first refresh could remove a second car on the same account. The
  account's discovered VINs are now stored per brand, so the sign-out decision knows the siblings
  even when no session has refreshed yet.
- A remote revocation failure during a fallback sign-out was dropped by the brand switch. It now
  produces a notice naming the account, so a server-side grant that survived is not silent.
- A deep link, notification or Shortcut that named a signed-out car used to re-add it silently.
  Selecting a signed-out VIN now does nothing; Bring Back is the explicit path.
- A charger paired to a car that was signed out kept the Home Charging card pointed at a hidden
  vehicle. Signing out one car now unpairs that charger and says so; its credentials stay, so you
  can pair it again after Bring Back.
- The panel header said "Checked 5 min ago" whenever Hisingen had fetched, even when the car's own
  data was hours old. It now reports the vehicle's time instead once that trails the fetch by more
  than ten minutes, so the line above the readings describes the readings.
- The shared reading age now includes odometer, location and health. It used to cover only locks,
  climate, battery, charging and range, so it could agree on "3 hr ago" beside an odometer from the
  previous day. Readings a provider does not timestamp no longer count as a disagreement.
- A new banner names the readings the vehicle reported hours ago, with the oldest of them, when the
  newest refresh carried them but their own report time is old. The existing last-known banner
  covers only fields the refresh left out, which is why a day-old odometer went unlabelled.
- A session that stopped polling now says so in the panel, above the last-known values, and in the
  menu-bar tooltip. Before, the failure was drawn only in the empty-state placeholder, so once a
  snapshot existed the panel kept showing it with nothing to say the account had stopped
  refreshing.
- A Volvo reading no longer shows the newest timestamp in the refresh instead of its own. Volvo
  updates each resource on its own schedule, and on one account the doors carried today's time
  while the odometer, tyres and diagnostics sat a day behind and the location two. Every card took
  the newest of them, so a day-old odometer read as fresh. Each reading now reports the age of the
  value it shows.
- Volvo refusing the app's own client ID now says so. Hisingen reported "Add your Volvo Developer
  Portal client ID…" as if nothing had been entered, which sent you back to retype the same
  credentials after Volvo retired the original `dc-` applications, and the retry loop continued
  until the new sign-in system was used.
- A Volvo sign-in that completed no longer reports "sign-in failed" when macOS cannot store the
  credentials. The token and the vehicles were already live at that point, and the browser flow had
  succeeded; a full disk returning ENOSPC on the Keychain write discarded a working session. The
  session is now kept, and the notice says the credentials were not saved and a restart will ask
  for sign-in again.
- Signing in again with the Volvo credentials already on file no longer rewrites the Keychain item
  for nothing. The write can fail for reasons that have nothing to do with sign-in, and skipping it
  removes a needless way to lose a completed session.
- Volvo's manual trip average speed was dropped and the automatic one showed in its place. Both
  now fill their own fields, and the combined figure still prefers the automatic trip.
- Altitude no longer reads "0 m" for a Volvo that has none to report. Volvo fills the third
  coordinate with exactly 0.0 in that case, so a zero is treated as missing.
- A Volvo reading's own timestamp, such as the time the doors or the availability were reported,
  was dropped, and the availability time was lost on every refresh. Both are kept now.
- Volvo timestamps with fractional seconds, such as 08:43:22.647Z, could decode as missing on
  macOS releases whose date decoder rejects them, which also lost the whole location reading. They
  decode on every release now.
- A Volvo field that reports an error, such as charging power with PROPERTY_NOT_FOUND, now keeps
  its error code as the reason instead of discarding the field entirely.
- An endpoint Volvo answers with 410 Gone, as it does for removed API versions, now stands down for
  an hour like a 404, instead of being retried every five minutes.
- A Volvo command that Volvo answers with a 422 now shows Volvo's own reason, for example that the
  car is already locked, instead of "Volvo rejected the request. Open Settings if this continues."
  Settings cannot fix that kind of refusal.
- A charging session the car was observed for only 70 to 90% of its length reported 70 to 90% of
  its energy. The integrated power covers the observed time only, so the missing stretch counted
  as zero. A session on 18 November showed 38.5 kWh for a charge that took 54.8 kWh from the
  battery and 57.2 kWh from the charger. When the integration falls below 85% of what the change
  in charge level implies, the charge-level figure is used. Sessions already stored with this
  error are corrected on the next launch, their saved cost scaled with the energy and their
  market-price cost cleared so it is worked out again.
- A Volvo command that times out, loses its connection, gets a server error or returns an answer
  Hisingen cannot read no longer says it failed and is "Retrying automatically." It now says the
  command may have reached the vehicle and to check its status before trying again, as it already
  did for Polestar. Commands are never retried automatically, so the old wording was wrong and
  invited a second horn or flash.
- A reading from an older poll no longer replaces a newer one that arrived over the live stream.
  Before, the lock, doors, battery or charging state could show its earlier value, for example
  "Unlocked" after a confirmed lock, until the next change. A reading is kept only when both
  carry a report time and the one already shown is later.
- A command that finishes after you sign out no longer files a receipt for the vehicle you signed
  out of, and adds no history row when "Erase history on sign out" is on.
- A command sent for a named vehicle (a link with a VIN, a Shortcut, or a notification button) is
  held back with "The target vehicle could not be loaded." if a different vehicle is loaded when
  it is about to send.

- A Volvo command result of `NOT_SUPPORTED`, `EXPIRED`, `CAR_IN_SLEEP_MODE`, `DELIVERY_TIMEOUT`,
  `CAR_TIMEOUT` or `INVOCATION_SPECIFIC_ERROR` fell through to the accepted fallback and read as a
  command the car had taken. All 22 documented statuses now map to an outcome or a reason, and
  `SENT` counts as in progress.
- Every Volvo request now carries `traceparent` and `vcc-api-operationid`, and the local request
  log records the same id, so a log line can be quoted to Volvo support instead of described.
- A Volvo response that came back with readable values no longer records a `property:unavailable`
  semantic error for an optional field the car lacks. The energy state answers every poll with the
  battery filled in and `chargingPower` missing, which used to flag all of them.
- Polling a sleeping car backs off to the 30 minute interval once its availability frame is more
  than 30 minutes old. A parked Volvo keeps answering with the frame it last sent, and the app
  spent about 100 requests in 8 hours learning nothing new.

- Notarization was rejected because Sparkle's bundled helpers (`Autoupdate`, `Updater.app`, both
  XPC services and the framework binary) ship ad-hoc signed, so Apple found no Developer ID
  signature and no secure timestamp on any of them. A production build now re-signs that nested
  code inside out before signing the app, and the archive notarizes and staples.

- Climate on a Volvo no longer reads "Unavailable". Volvo reports no climate status, so the Now
  control fell back to that word forever and always offered Start Climate: a climate started from
  the app could not be stopped. Activity now comes from the command ledger when the car reports no
  status, so Start flips to Stop, the fan spins, and the climate polling cadence engages.
- The charge target and current limit are read-only where the vehicle service has no write for
  them. Volvo's public API reports both values and cannot change either, so the controls rendered
  as sliders that were reachable and permanently disabled. They now show the value with one line
  saying it cannot be changed here.

- The "Showing last-known values" banner no longer pins itself on a domain the provider never
  serves. Volvo reports software updates, vehicle weather and charging schedules as unavailable on
  every refresh; those were unioned into the retained set unconditionally, so the banner sat on
  data from hours earlier and could not clear because nothing could ever refresh it. A retained
  mark now requires the previous snapshot to hold a value for that domain.

- Location errors now follow Volvo's documented meanings. A 403 is "scopes missing in the Bearer
  token", so it means `location:read` was not granted and the fix is the approved-permissions
  switch, not a regional restriction as the app used to claim. A 404 is "No location found for
  vin", which resolves as soon as the car parks somewhere, so it no longer stands the endpoint
  down for an hour.
- A Zaptec charger that reports its network mode as "none" used to hide the connection row,
  because that value resolved to nothing instead of to the state the charger reported. It now
  reads **Not connected**, like every other mode.
- The line the charging card shows when a vehicle service can report a charge target or current
  limit but has no write for either stayed English in every other language. It is translated in
  all 14 locales now, and two obsolete Volvo subscription strings are gone from each file.

## [3.0.1] - 2026-11-19

### Added

- The home charger is a card of its own. It sits right after Charging on Now and Plan by default, and
  Car or a tab of your own can take it from Add Cards, so you can move, hide or reorder it like any
  other card. It shows only while you are signed in to the charger's service (the saved NexBlue,
  Easee or Zaptec login, or the Home Assistant token). Without one it does not draw and Add Cards
  does not offer it. A card you placed earlier reads "Sign in required" in Settings until you sign
  in, and a tab you had arranged keeps the charger beside Charging after the update.

- The Charging Planner now follows the contract set in Settings → Electricity instead of always
  planning in whole hours. A 15-minute contract plans in quarter-hour steps, so a charge that needs
  an hour and a half no longer waits for two whole hours. A fixed rate is priced from your own rate
  instead of the market, and honours the night tariff when you have one switched on, so a cheap
  night still wins. The card hides the market source and the elprisetjustnu.se line while the rate
  mode is fixed, because neither applies.

- Choose the country your grid company bills in, then the tariff within it. Settings →
  Electricity → Grid Tariff adds a Country row offering Sweden, Norway, Denmark, Germany and the
  Netherlands. The country your connected Tibber home sits in is offered beside the picker, read
  from the home's time zone, so it rarely needs choosing. Sweden is the only one whose published
  rates ship with the app, so the other four say so and ask you to copy the fee from your invoice
  as a custom tariff. Changing country keeps
  the high-load window and clears the rates and the fixed fee, because a rate written in one
  country's currency is a different number in another's.

- Settings → Electricity → Grid Tariff says when the selected Vattenfall tariff belongs to a grid
  company other than yours. Vattenfall Eldistribution is one of several Swedish operators, and
  applying its transfer fee to another operator's meter would put a wrong price under every cost
  the app shows.

- When a NexBlue charger reports that charging is disabled, its card says so and **Charge now**
  stays disabled until charging is turned back on in myNexBlue. A reading older than the usual ten
  minutes is not trusted for this.

- Connect a Perific house meter in Settings → Electricity → House Meter. Sign in with your Perific
  account and the charger card shows what the whole house draws; while the car charges it splits
  that into the car and the rest of the house. A House Meter list gives voltage and current in each
  phase and today's imported energy. Car Share of House Load in Log reads the meter's hourly import
  when Tibber is not connected. It is read only: Hisingen never changes anything in Perific and the
  charger's load balancing stays as it is. Power is worked out from current and voltage, so it can
  read slightly above what your supplier bills, and a reading older than three minutes is shown as
  last known. Perific has no public interface, so this uses the same cloud as the Perific app and
  could stop working if Perific changes it. The new wording is translated into Swedish; the other
  languages show English for these strings until they are translated.

- See how each NexBlue charging session began and ended. Open a session in Log and its details add
  Started (at the charger, remotely, by schedule, by an administrator, on plug-in or after an
  error) and Ended (cable unplugged, charge complete, remotely, by schedule, held by load
  balancing, and others). A power loss or an emergency stop is marked with a warning. Sessions
  imported earlier gain their reasons the next time they are imported.
- Read the NexBlue charger's supply on the charger card. A new Charger details list shows voltage
  and current in each phase, the current limit, the cable rating, the circuit fuse, the phase mode
  and the charger's network. While charging, a line under the session figure shows each phase's
  current against the limit. The limit row says when the cable or the circuit fuse is lower than
  the limit you set. Home Assistant and the other direct chargers report none of this, so their
  card is unchanged. The new wording is translated into Swedish; the other languages show English
  for these strings until they are translated.

- Switch saved charge locations on or off in Settings → Features → Charging & Energy. It is off
  by default, including after an update. While it is off, Hisingen does not read the places saved
  on the car, so the saved-locations list on Plan and the Car card stay empty, and the
  Home Charging place picker has nothing to offer. This covers both the Polestar ID and the Data
  Portal connection. Turning it off clears the locations already on screen.
- Plan charging from your Tibber prices. With Tibber connected in Settings → Electricity, the
  Charging Planner and the charge-to-target estimate read Tibber's 15-minute prices first. They
  fall back to Elpriser (elprisetjustnu.se) when Tibber is not connected, does not answer, or has
  less than an hour of prices ahead. After a failure Tibber is asked again at most every 15
  minutes. Tibber's price already includes taxes and its markup, so your markup and VAT settings
  apply to Elpriser prices only.
- Add your network fee to Tibber's prices. Settings → Electricity → Electricity Supplier has a
  "Network fee, öre per kWh" field. The planner adds it to Tibber's price, and charger sessions use
  it when the charger has no fee of its own. A fee set on the paired charger still wins. Costs of
  past sessions priced from market prices do not use it.
- Read Tibber's price level in the Charging Planner. With Tibber connected, "Now" and "Planned
  average" add Tibber's own rating of that price, from very cheap to very expensive. The planned
  window shows the level most of its quarter-hours sit at. Elpriser prices carry no level.
- Show how much of the house's electricity the car used. With Tibber connected and a home charger
  measuring sessions, Log → Charging Trends adds Car Share of House Load, House Consumption, Car at
  Home and Rest of the House for the selected period, from Tibber's hourly meter readings. Only
  charger-measured home sessions count, because charging elsewhere never reaches the house meter.
  Hours Tibber has no reading for are left out instead of counted as zero.
- Show your Tibber home's price area and grid company in Settings → Electricity. When the price
  area differs from the zone the planner reads market prices for, Settings offers to switch to it.
- Show where the planner's prices come from. A Prices row under the Charging Planner header reads
  Tibber or Elpriser. When Tibber is connected but did not answer, it reads "Elpriser, Tibber
  unavailable" in the warning colour, and its info button gives the reason.
- Show missing prices on the planner's chart. Once tomorrow's prices are due and have not arrived,
  the chart keeps room for them and marks it "Not published yet", where it used to end early.

- Log keeps three more readings and draws them. Battery level is stored whenever it moves a point,
  when the plug state changes, or after half an hour of quiet, and Battery Health now shows it with
  the stretches spent plugged in shaded and any software update marked. **Lost While Parked** gives
  the average loss per day, counted only between two unplugged readings with no trip in between, so
  it is a floor. The software version is logged when it changes. The energy used since the last
  charge, split into driving, climate, battery and other, is stored hourly and charted as **Energy
  Use by Month**. All of it follows the charging-history switch except the software version, and
  all of it is erased and pruned with the rest of the vehicle's history (a year, or your sample
  retention).
- The charging curve card is rebuilt around one shared time axis. Charge level, power, current and
  voltage are separate charts with the same plot width and one scrub cursor through all four, a
  charge-target line, an average-power line, a shaded 10 to 80% span, shaded observation gaps and
  shaded stretches where the car reported zero power. A voltage reading far from the rest stays on
  the chart as a labelled dot instead of stretching the axis. The figures (energy, added, duration,
  peak, price) now sit above the charts, and what the charger itself measured and billed is
  shown with the battery-side energy, any unpriced energy and the cost assumptions.
- The charging curve card draws the price per kWh through the session as a stepped line on the
  shared time axis, with the scrub cursor reading it out. A dashed line marks the average weighted
  by the energy that flowed in each slot, so idle time costs nothing. With Tibber connected the price
  is Tibber's 15-minute price plus the grid transfer fee, as the session cost uses. Without Tibber,
  or past the month Tibber keeps, it is the spot price for your zone, with your rate settings added
  when the rate is automatic. A line under the chart names which one it is.
- A charging session the home charger measured now leads with **Total Price**: the charger's energy
  priced at Tibber's rate with the grid fee. It replaces **Tariff Cost**, which priced the
  battery-side energy at the typed-in rate and could show half the real amount. Sessions with no
  charger reading say **Estimated Cost** instead. The sessions list shows the same figure. A
  **Pricing** row says whether the price was worked out per 15 minutes or from the session total.
- Overlay previous session now has a legend and compares power as well as charge level.
- When a home charger is paired, the power it reports is stored once a minute during a session and
  drawn over the car's own power curve.
- Each charging session takes a short note, shown in the sessions list.
- Charging Trends adds **Saved vs Fixed Rate** (market-priced sessions against your fixed rate), a
  peak-power-by-session chart and energy by time of day. Efficiency adds **Cost per 100 km or
  mi**. Distance adds consumption against temperature, and consumption normalised to 15 °C by
  month. Each trip shows its energy in kWh. Overview adds **Recording Coverage**, the hours per
  day Hisingen was running, so a quiet day is not mistaken for an idle car. This Month vs Last
  shows what the month comes to at the current pace, and Odometer shows battery warranty
  distance remaining and when the limit is reached at your pace.

### Changed

- Now puts actionable warnings above the vehicle and the departure link directly below the quick
  controls. Live charging power and the estimated finish appear together on the Charging control.
  Open Vehicle details for the latest charging session, the planner, parking and other readings.
- Plan starts with departure and schedules. Log moves charging sessions and recent activity above
  longer-term trends. Car puts parking, access, tyres and service ahead of specifications.

- The links on Now that take you to another place (Open in Plan, Battery Diagnostics, Latest
  Charging Session, the departure check, Details, Open in Maps) are rows with a chevron, like
  Charger Details, instead of outlined boxes in four widths. Outlined boxes are kept for buttons
  that act. "Open Charging Controls" and "Open Charging Planner" both said "Controls" or "Planner"
  for a tab called Plan, and now read "Open in Plan".
  The same rows now serve Car, Plan and Settings, and "Open History" reads "Open in Log".
- Command receipts show the green check only when a reading matches; an acknowledged command gets a
  plain outline. A finished charge says "Charging complete" instead of "Not charging". The charger's
  Pause, Charge Now and Resume stay on Now beside the link to Plan, and Edit plan is a row. The car
  chips mark the chosen car with an underline and no longer shift on selection, and the footer's
  vehicle menu steps aside on Now while the chips list every car. The temperature shows beside the
  weather symbol. Disclosure rows say whether they are expanded, the footer's update button reads
  "Update to v…" in the panel's button style, and open doors no longer pulse.
- Now keeps live readings and quick controls together. Open the full charging planner or departure
  check in Plan, the latest saved charging session in Log, and parking or battery details in Car.
  Custom tabs use the same vehicle overview as Now. The tyre schematic defaults to Car. If you
  placed it on Now or a custom tab, it stays there.
- Plan puts vehicle timers, Home Assistant charging plans and NexBlue schedules in one list, labelled
  by where they run. Vehicle and home charger controls keep their own status and actions. Calendar
  preconditioning, charging auto-start and command routines sit together under Automation.
- Log groups charging, driving, energy and fuel, cabin readings, and activity. Open a charging
  session from the list to see its curve, or open the sessions behind a location summary. The export
  menu distinguishes the selected period, full history and samples from the selected session.
- Car groups parking and access, vehicle software, battery details, specifications and service.
  Recent activity opens the full record in Log.
- Settings search shows the matching cards. Account permissions, sign-out and per-car
  preferences are under Accounts. Electricity has one price-zone picker, and planner alerts are
  under Notifications. Tabs & Cards holds layout choices, including Controls on Now. Privacy & Data
  holds redaction, command authentication, retention and backups. Hiding a card now leaves its
  data-fetch preference alone.

- Start the main fuse on a Vattenfall grid tariff from the fuse your Tibber home reports, instead
  of the usual 25 A. It can still be changed, and the fixed yearly fee follows it.

- Name a NexBlue charger by its model in the pairing list and Settings, such as "NexBlue Edge 2",
  instead of its serial number. Two chargers of the same model keep a short serial suffix.
- Hide the overnight timer when a charger is shared with your account by invitation. NexBlue lets
  only the owner read or write a charger's schedule, so the button used to lead to a refusal.
- Open Settings → All faster and scroll it more smoothly. The cards are built as they come into
  view instead of all at once.
- Start the Smart Charging Planner's one-minute timer only when the planner is available, instead
  of on every launch.
- Delete the old car-image folder under Caches once instead of reading it as a fallback. A render
  that only existed there is downloaded again.
- Run the theme-rename migration once at launch. Importing settings still applies it every time.
- Normalise a VIN in one helper instead of 42 inline copies. Nothing about how VINs match changes.
- Redraw the Charging Planner so the prices are easy to read. The cheapest window leads as the
  largest time, with its day and the energy it charges underneath. The planned average and the
  price now sit as figures over labels, in kr/kWh, followed by what waiting saves. They used to be
  part of one sentence.
- The planner's price chart draws a bar per slot the contract settles at: one per hour for an hourly
  contract, one per quarter hour for a 15-minute one, with quarter-hour prices averaged into the
  hour when the contract is hourly. Bars start at zero and are all one grey. The planned hours take the live
  colour, amber in Monochrome Precision, on a faint band of the same colour, where they used to be
  green. Height is the only thing that shows price, so the chart no longer depends on colour or
  opacity. Gridlines carry real kr values, a hairline and the weekday mark each midnight, and a
  tick marks now. Hover a bar to read its hour and price, as before. A negative spot price extends
  below zero.
- The planner's charge sentence now reads "Charge 45.4 kWh over 7 h to reach 90%". Its average and
  current price moved into the figures above it.
- Add the "Planned average" label and the shorter charge sentence in all 15 languages. The Chinese
  charge sentence was untranslated English and is now translated.
- The Current price row in Settings → Electricity shows the price from the source in use, with a
  line saying where it comes from. With Tibber connected, the markup fields below do not change
  it.
- The new Tibber, network fee and price-source texts are translated to Swedish. The other 13
  languages show the English text until they are translated.

The remaining entries here are code cleanup. Nothing on screen changes, and the CSV, JSON and
backup files keep their columns, number formats and quoting.

- Build the trip and charging-session CSV columns in one place. Exporting the full history and
  exporting the selected period still differ as before: the full export writes plain numbers and
  turns commas in a location name into spaces, and the period export uses your language's number
  format and quotes cells. The period trip export no longer quotes the trip ID and VIN twice,
  which only differs for a value containing a comma or a quote.
- Share one ISO 8601 date formatter and one ISO JSON coder across the exports, the backup and
  the diagnostic report, in place of 18 formatters and 4 coder variants.
- Route 11 of the 12 save panels (CSV and JSON exports, settings export, vehicle report,
  charging history, capability matrix, diagnostic report) through one helper. The Factory
  Passport, history-tab and diagnostic exports still wait on the panel as before. The vehicle
  image save keeps its own panel because it writes on a background task.
- Replace the nested fallback chains behind the vehicle title with one ordered list per label
  format.
- Share one cancellation check across the Polestar provider's catch blocks and map an
  unrecognized error without a per-brand switch whose two branches were identical.

- Every Log chart uses one time axis that follows the Time Format setting (it printed bare hour
  numbers before), one trailing value axis with the unit above it, flat fills and square bars. The
  scrub cursor is on most time-series charts instead of four, and it no longer redraws the whole
  dashboard.
- The charging curve draws every series as a step that holds its last reported value. Power used to
  be drawn linearly, which drew dips to zero between two samples that looked like real events.
- Consumption and fuel charts plot in the unit you chose. They plotted kWh/100 km and L/100 km
  under a header already converted to mi/kWh or mpg.
- The Charge level trace draws each charge from where it started to where it ended and fits its
  range to the data when the charges cover less than 60 points.
- Tyre lines draw rear tyres dashed and front solid, and the tyre the leak check suspects heavier,
  because two of the four theme colours are near-identical greys in Monochrome Precision.
- Charging charts use one colour per quantity (charge level, power, current, voltage).

### Fixed

- Daily charging timers now appear on Plan and save without sending weekday selections the car
  rejects.
- The sign-out confirmation now says when signing out will erase local vehicle history.

- Fixed a sign-in prompt that could appear after a restart or app update while Hisingen restored
  a saved Polestar or Volvo session. If you open the menu bar panel while it connects, it shows
  the last known vehicle data when available or a connecting message.

- Stop a NexBlue charger that is delivering power from reading "Waiting for the car to start
  drawing power". A current power reading now wins over a waiting charging state.
- Make Settings → Tabs & Cards list the cards each tab actually draws. The six Now cards that
  moved into Car in 3.0 no longer appear as rows on Now, and an older layout keeps the lock,
  windows and software controls that moved to Car. Plan's Routines card is listed and can be
  switched off, and the card count leaves out section headers. The picker on a shipped tab offers
  its own cards and any card that stands on its own from another tab; a borrowed card draws below
  that tab's own cards. Cards that own a tab's own state stay on the tab that gives them that
  state.
- Finish the per-tab contract. Switching a card off on one of your own tabs hides it there only,
  and a card switched off on its own tab can still be placed on one of yours. Removing a card from
  one of your tabs leaves the card on the tab it came from. A row says "Not reported" when the car
  has not sent the reading, "Not supported" when the vehicle cannot support it, and "Data off"
  when its reading is switched off. The pane reopens on the tab you were arranging, marks hidden
  tabs in the strip, and gives the reorder arrows a larger target.
- Keep a charger login that was saved before pairing. Signing in to NexBlue, Easee or Zaptec saves
  the login, but a charger is only paired with "Pair charger". Leaving Settings first sent you back
  to the Home Assistant choice and an empty sign-in form, so the login looked lost. Settings now
  opens on the vendor with a saved login, reads its chargers again, and shows "Signed in to
  NexBlue" with a Sign out button. If the vendor no longer accepts the login, you are asked to
  sign in again.
- Stop a failing Polestar software-schedule read from holding every refresh for about six seconds.
  When `GetSchedule` fails with an invalid response, it is skipped for six hours on routine
  refreshes. Command verification still asks for it.
- Request Polestar charge locations once per refresh instead of twice. The schedules read and the
  locations read now share one request.
- Make the Live API Diagnostics list scroll and search without stalling. It no longer rebuilds
  every row each second, searches large payloads without copying them, and filters off the main
  thread. Requests that share a timestamp are separate rows, so expanding one no longer opens the
  others.

- The "Limited data" warning no longer appears on every charging curve. It judged a session of a
  few hours by a rule that needs two weeks.
- Cabin temperature breaks at stretches with no readings, as its caption says, and its setpoint has
  a legend.
- The hour-of-day histogram no longer cuts its first and last bars in half.
- Chart legends and the data-confidence note moved up from 8pt to 10pt.

### Removed

- Remove `ServiceErrorPolicy`, a wrapper that returned the error it was given. Callers use
  `VehicleServiceError.map` directly.
- Remove helpers nothing in the app called: the stable state-of-health wrapper, the range
  against WLTP percentage, the charging-by-departure message wrapper and the status item's
  context-action list. The wallbox read helpers that only tests used moved into the test target.
- Remove the unused `isConfigured` and `hasDataPortalCredentials` flags from the generated
  Polestar secrets file and its generator. The release-script fixture test now checks that the
  client secret is empty instead.
- Remove protocol doc comments in `VehicleProviding` that described members declared elsewhere.

## [3.0.0] - 2026-11-16

### Added

- Redraw the panel around four reading surfaces. Now answers what the car last reported and what
  you can do next, with quick controls for locks, climate and charging under the car. Plan opens
  with the departure time and a 24-hour ruler of charge windows and climate timers. Log opens with
  the period and a trace of recorded charging. Car reads as a type plate.
- Now shows the outside temperature and a weather icon beside the vehicle name. Click it to see
  the condition, feels-like temperature, humidity and observation time. The weather card labels
  cached data “Last known readings”.
- Choose which control cards sit under the car on Now, and in what order, in Settings →
  Appearance: locks, climate, charging, charge limit, current limit, air cleaning, windows, honk and
  flash, and tailgate. Each choice is a tile shaped like its card, numbered by its place on Now, and
  a tile that cannot draw says why. A card draws only when its remote feature is on and the car
  reports the capability.
- Charge Limit and Current Limit cards on Now. Each press raises the limit one step and the card
  names the result, for example "Raise to 85%". Choose a 5% or 10% step in Settings → Appearance →
  Controls on Now → Limit step. The step is a share of the highest value your car allows, so 5 or
  10 points of charge target and about 2 or 3 A of a 32 A cap. A press builds on a limit the car has
  not applied yet, and the card says so until it does. At the maximum the next press restarts the
  limit at 40% of the highest value your car allows, so you can work your way up again, and a pencil
  on each card opens a field to type the value.
- Type the current limit in Plan, and set a saved charge location's amp limit by typing it or by
  stepping it with the same restart at 40% after the maximum.
- The Climate card counts down the time the car reported, redrawn once a minute, until the next
  reading arrives.
- Motion on every Now card: the cards arrive in order, changing values roll, the fan turns while
  climate runs, the symbol breathes while the car charges or the air is cleaned, and a card's symbol
  pulses while a command waits for the car. Reduce Motion turns the continuous motion off.
- Make a theme from an accent and a light and a dark background. Hisingen moves the picked colours
  only as far as they need to go for text to stay readable in both appearances, previews the
  result, and offers the theme beside the shipped ones, including per-brand and per-vehicle
  choices. Themes are kept in the local database, so they survive app updates, a reinstalled app
  and reset preferences, and they travel with database backups and settings exports.
- Connect Tibber in Settings → Electricity → Electricity Supplier with an access token, and
  Hisingen prices charger sessions from Tibber's own 15-minute prices with no Home Assistant. A
  missing price slot is shown as missing, the network fee is the only addition to Tibber's all-in
  price, and a Tibber failure falls back to your electricity settings without stopping the import.
  The token is kept in the macOS Keychain only.
- Connect an Easee or Zaptec charger directly, with the account you use in the vendor's app and
  no Home Assistant. The charging card shows status, wall power and delivered energy, Charge now
  and Pause stay pending until a charger reading confirms them, and finished sessions come from
  the vendor's own list into History with the charger-measured kWh. Plans, Edit plan and the
  Hisingen component stay with Home Assistant, so a direct charger offers status, controls and
  history. The account and password are kept in the macOS Keychain only and are deleted when you
  sign out or erase data.
- Connect NexBlue directly from **Settings → Electricity → Home Charging** with your myNexBlue
  account. Hisingen keeps the refresh token in the macOS Keychain.
  - **Charge now** and **Pause** require fresh charger status. Accepted commands wait for
    charger confirmation, and refusals such as disabled charging have specific messages.
  - **Cheapest overnight charge** previews a one-time window using Swedish spot prices and the
    charger's time zone. Save it to an eligible charger with an owner account and an open schedule
    slot. Hisingen reads the timer back after saving.
  - **Import earlier sessions** checks a date range of up to one year. Settings shows the last
    successful import time and range. Repeat imports keep one copy of each session, including
    separate sessions reported before and after a pause.
- Connect a charger that Home Assistant manages, such as NexBlue, to see what it reports beside
  the car's own charging state, run its charging plan, and record the energy and cost it measured
  with each session. Charger figures appear in History rows, the CSV exports and the handover
  pack. The long-lived token stays in the Keychain and is never exported.
- Home Charging in Settings → Electricity: enter the Home Assistant address and token, let Hisingen
  find a NexBlue charger or map its entities by hand, and pair it with one car and one saved
  location. Pairing is always your choice. A shared charger, or a car that is merely nearby, is
  never treated as proof. Home Charging is optional and nothing changes away from home. Hisingen
  still opens when Home Assistant is unreachable and shows the last reading with its age, then
  refreshes when the Mac wakes. macOS asks once to allow access to the local network.
- The home charger card shows battery, target, charger status, wall power and the energy of the
  session. It says whether the cable is confirmed by the charger or inferred from the car, shows
  "Waiting for available power" when a load balancer holds the charger back, and flags a charger
  that is enabled but delivering no power. Charge now and Pause stay pending until a charger
  reading taken after the command confirms them, and the card reports a rejection or a result it
  could not confirm.
- Plan home charging with Add X kWh by a time, or Reach X% by a time when a fresh battery sensor
  exists that does not come from the charger. The plan picks the cheapest 15-minute Tibber windows,
  prefers one unbroken stretch, learns your charging rate from recent sessions, plans again from the
  energy delivered, and says when the target is unlikely. Deadlines show in your home time zone.
  Plans live in a small Home Assistant component, `hisingen_home_charging`, so they survive a
  Home Assistant restart. Charge now overrides a plan,
  Pause holds it until you resume, and the car's own limit stays the ceiling. While Home Assistant
  owns a plan, Hisingen's own scheduler stands down, and the editor lists what else may compete: car
  schedules, optimised charging, a charger delayed start and automations that use the charger.
- Charger-measured energy sits on the same History row as the car's record, with its source and
  time, apart from the battery-based estimate. Repeated syncs, reconnects and Mac sleep add no
  rows, a session is matched to a car by the charger and the time it overlaps, and a session that
  could belong to more than one car stays unassigned. The component records sessions that finish
  while Hisingen is closed. Cost uses Tibber 15-minute prices when they exist and otherwise an
  estimate that names its method. A missing interval is shown as missing, and the network fee is
  added only where the price source leaves it out. This follows Settings → Privacy → Store charging
  history, which is off until you turn it on.

### Changed

- Replace the translucent card surfaces with an opaque canvas, studio fills and hairline rules,
  and give the Hisingen theme neutral grey in both appearances with a functional orange signal
  colour.
- Fill an active control card (running climate or air cleaning, a charge in progress) and the
  charge line with the theme's own accent, written in the canvas colour for contrast. Monochrome
  Precision, whose accent is ink, uses a warm amber.
- Move lock, window and locate, and software install controls from Plan to Car, beside parking
  location and software. Start Climate lives on Now, which now starts climate with the
  temperature, seat and steering-wheel settings saved on Plan. A control you placed on Plan
  yourself, or one your Car layout does not show, stays on Plan.
- Show the last check below the vehicle name on Now, with a shared reading age when the
  readings agree.
- On Car, give Lock and Unlock a solid button and group window controls separately from the
  light and horn commands. The groups stack when space is tight, and the reported lock and
  window states stay readable while a command is sending.
- Put the street address first in Parking Location and show a menu indicator on Open in Maps.
  Software release notes now read across the full width, and installation messages use body text.
- Include the Now control choice and your own themes in settings exports.
- Show the current-limit and charge-target presets in Plan as underlined choices with the reported
  limit marked, in place of the small outlined buttons, and drop the warning colour from the
  charging sliders.
- Rename two themes to Charcoal Gold and Circuit Blue and update their descriptions. Colours are
  unchanged, and a theme you already chose carries over, including from a settings archive
  exported before the rename.

### Fixed

- Stop offering Charge Now on a car that is already charging on its own schedule, or whose cable
  is disconnected. During a charge-now override the card offers Resume Schedule.
- Show Windows Closed only when the vehicle reports every side window closed.

### Screenshots

Screenshots use sample vehicle data.

![Full Now panel with a Polestar 2, its last check, weather, battery, estimated range and quick controls](assets/screenshots/3.0.0/now-full-panel.png)

![Now header with the last check below the vehicle name and the weather control at the top right](assets/screenshots/3.0.0/now-header.png)

![Ambient Conditions popover with the observation time, outside temperature, condition, feels-like temperature and humidity](assets/screenshots/3.0.0/now-weather.png)

![Car tab showing software release notes, parking location, the primary Unlock button and separate window and vehicle locator controls](assets/screenshots/3.0.0/car-controls.png)

#### NexBlue

These screenshots use a sample NexBlue charger.

![NexBlue charger card waiting for confirmation after Charge now](assets/screenshots/3.0.0/nexblue-charger-controls.png)

![One-time overnight charge preview with a three-hour window](assets/screenshots/3.0.0/nexblue-overnight-timer.png)

![Date range picker for importing earlier NexBlue sessions](assets/screenshots/3.0.0/nexblue-import-range.png)

![Home Charging settings showing the last successful NexBlue import and date range](assets/screenshots/3.0.0/nexblue-import-summary.png)

## [2.0.14] - 2026-11-09

### Added

- Reorder the tabs themselves. Drag a tab in Settings → Tabs & Cards, or use Move to First, Move
  Left and Move Right from its context menu or the arrows beside the selected tab's name, so a
  tab you just built can sit first instead of always landing last. Restore Tab Order puts the
  shipped order back and leaves each tab's cards where you put them.

### Fixed

- Read Polestar target state of charge, amp limit, software status and climate timers from the
  first streamed reply instead of waiting for the closing status, which the chronos and OTA
  services hold back until the deadline. Climate timers no longer fail reply validation over
  their packed weekday list.
- Note an unconfigured Developer Portal once instead of warning on every refresh.
- Show when the app last checked a sleeping car's reading.
- Estimate a range-based state of health for the XC40 Twin Engine from its own electric WLTP
  figure and pack (45 km, 10.7 kWh) instead of the battery-electric XC40's 570 km and 75 kWh.

## [2.0.13] - 2026-11-02

### Fixed

- Keep active telemetry reads running when a connection test restores the current Polestar session.
- Retry provider-cancelled refreshes instead of reporting a network error.
- Limit optional software-status reads so an unresponsive service does not delay vehicle refreshes for a minute.
- Include redacted Data Portal failure details in diagnostic logs.

## [2.0.12] - 2026-11-01

### Added

- decode the Polestar C3 per-period energy breakdown (driving, climate, battery, other), battery
  discharge power limit, manual preconditioning and cold-battery status, and climate warnings;
  show them in Battery Diagnostics and Needs Attention, and post a notice once per climate
  session when the run time is nearly used up or the battery is too low
- show "Not reported by this vehicle" on the software card when the car does not report update
  status, instead of an unavailable badge
- keep a local tyre-pressure history with a four-tyre chart and a possible-slow-leak hint, and a
  warning timeline that records when each warning first appeared and when a covering report
  cleared it
- estimate the next service date from the last 30 days of driving, and hint at frost or a cold
  battery before a scheduled departure using an hourly Open-Meteo forecast fetched in the same
  request as current weather
- show "At <location> since <time>" when the car is within 150 m of a saved charge location, and a
  per-location charging cost table grouped by currency in History
- offer Retry on a failed command when the failure proves it did not run, Undo on a reversible
  command for 30 seconds, and saved command routines that run steps in order and stop at the first
  failure
- add opt-in notifications for a car left in convenience mode and a daily summary, plus Lock and
  Mute This Vehicle actions on vehicle alerts
- add URL routes for cabin cleaning, windows, tailgate, trunk, charge-current limit, charging
  override, OTA and engine commands, through the same confirmation and capability checks
- add VoiceOver actions to the menu bar item and an hour-and-price readout on the price curve
- export a handover pack for selling the car: summary, charging and trip CSVs without locations,
  an optional VIN, and a checklist of the steps that happen in the manufacturer app or car
- pace Polestar Data Portal polling so a day stays under 9,000 of the 10,000 daily calls, and show
  the projected count in Settings
- name individual failed lamps under the exterior lighting row

- document the recovered Polestar `GetMyCars` protobuf schema, with every tag of the app's own
  `car_information` classes, its enum tables and the verification against a captured frame, in
  docs/research/polestar-protobuf-field-decode.md
- decode the Polestar `GetMyCars` lock, unlock, climatization and charge-timer enums and the gross
  vehicle weight rating, and gate remote locking, remote unlocking, preconditioning and saved
  charge locations on what the car reports instead of the model table
- keep the tailgate control on cars whose unlock type is trunk-only, and explain a disabled
  Unlock on cars whose unlock type is none instead of promising an unlock that cannot happen
- show the reported climatization type and maximum preconditioning runtime on the climate card
  instead of a fixed claim that fits every car
- surface the per-location charge timer and departure-time limits from `GetMyCars` in the Info
  capabilities inspector under "Backend Control Settings"
- show the reported gross vehicle weight on the Info specs card as well as the capabilities card
  and the factory passport export, localized in every supported language
- claim plug and charge on the Info capabilities card only when the backend also sends the
  plug-and-charge identifier; the wire flag and the REST projection disagree on this car
- name the vehicle type, front grille variant and model year groups of the Polestar
  `visual_id` string on the Info specs card, and keep the other groups positional until their
  code table is verified
- show reported vehicle usage mode in Info connectivity details, including vehicles without
  separate network diagnostics
- decode Polestar charging-status V2 and automatic-trip consumption from reconstructed
  descriptors, correct climate seat/wheel requests and normalize their heating levels
- add opt-in read-only field research and anonymized idle/active capture regression fixtures
- decode Polestar C3 vehicle usage mode, use range in miles when kilometre range is absent,
  and show separate manual-trip and automatic-trip energy totals in Battery Diagnostics
- document accepted Polestar wire mappings and remaining evidence gaps in
  docs/research/POLESTAR_FIELDS.md and docs/research/polestar-live-decoding-2026-10-30.md
- add THIRD_PARTY_NOTICES.md crediting Polaris, pypolestar and polestar_api, Sparkle,
  Open-Meteo and Elpriset just nu.se; the app bundle now carries it with LICENSE and
  Sparkle's own license
- add regression coverage for privacy erasure, legacy migration failures, charging planner
  cancellation and vehicle switching, electricity price coverage, notifications and gestures
- show whether scheduled charging will finish, including "cannot complete" and "smart charging
  will not finish", instead of collapsing every plan to "Scheduled"
- add since-charge distance and average speed to the trip computer from the C3 odometer reading
- compare measured tyre pressures with the car's reported reference pressures
- explain why a climate session started or failed, including the reported error reasons
- show "Update status not reported" on cars that do not advertise update status, instead of
  claiming that no update is available
- offer windows, Charge Now / Resume Schedule and pre-cleaning from the menu-bar Quick Controls
- erase cached car artwork from memory, disk and SQLite on sign-out and on "Erase local vehicle
  data"
- estimate battery health from high-confidence charging sessions in addition to the 100% range
  reading, and show a fused value when both methods agree within tolerance instead of hiding
  a method conflict behind one number
- keep the uncapped range-based health figure alongside the displayed value capped at 100%,
  so an understated WLTP reference stays visible instead of flattening to 100%
- fit the health trend with a median-based slope that ignores a single bad range reading,
  and report the median of recent milestones as the stable figure
- document every backend field Hisingen does not yet wire, with wire type, enum table, the
  live capture evidence behind it and the public cross-client sources, in
  docs/api/polestar-unwired-fields.md
- decode the remaining named GetMyCars tags into the capabilities inspector: the reporting
  flags, notification matrix, end-of-ownership actions, account linking, parking assistance
  type, trip reporting, device pairing, bidirectional charging and the preconditioning
  duration appear as equipment rows and a new Backend Reporting disclosure, shrinking the raw
  "Unwired Backend Fields" list to Charging 35.43, the one field no client schema names
- caption the climate card with the reported heater type and with whether the car heats seats
  and the steering wheel on its own in cold weather
- read back the repeats-weekly flag on climate timers that Hisingen itself already writes,
  instead of inferring repetition only from the weekday list
- retain unknown wire fields on the air-quality, charge-target and amp-limit reads as
  hidden-until-data rows, so a new backend field stays visible instead of being dropped
- render retained raw binary fields as their decoded wire structure (for example
  "1: 1787835643") instead of a hex dump, so backend fields no client schema names stay
  readable until they are identified

### Fixed

- stop Polestar climate start and charge-level changes from failing with "The command may have
  reached the vehicle" when the car had answered: the backend keeps these streams open after
  replying, so the call deadline ended them, and a complete reply followed by that deadline was
  reported as an unknown outcome; it is now accepted, while a deadline inside a frame or before
  any reply still reports an unknown outcome
- wait at most 15 seconds for a Polestar command to close instead of 60, and report a call
  deadline on the HTTP/2 connection as a deadline instead of a cancellation, which callers
  could mistake for the user cancelling
- replace the Siri phrase value "undefined" in 14 locales and fail the localization check on any
  placeholder value
- decode Volvo `INITIALIZATION`, `POWER_AVAILABLE_BUT_NOT_ACTIVATED` and
  `OTA_INSTALLATION_IN_PROGRESS`, read location speed, and stop fuel and engine-status reads for
  battery-electric Volvos
- advance the database migration cursor after the v5 step, which left later migrations unreachable
- stop a Data Portal health report without tyre fields from counting as a tyre all-clear
- make sign-out stay signed out: an explicit per-brand flag now suppresses auto-restore
  from built-in developer credentials plus the lingering server-side grant, and relaunch
  no longer re-discovers the vehicle until an explicit save or sign-in clears it
- clear all brand credentials on sign-out (email, portal IDs, Volvo custom app, VIN,
  Keychain items, memory cache) and invalidate the session cache, so deleting
  credentials and restarting does not auto-login
- keep password and command grants across a cancelled or failed sign-in: authenticate
  and web authorization no longer wipe the warm session to open the window, and a
  dismissed login restores the prior session
- scope dead-grant clearing to the grant the IdP refused: a dead web session no longer
  deletes the independent command grant, and password re-login preserves and re-verifies
  it instead of deleting it
- discover OIDC before reporting command authorization state, persist a fresh command
  grant before verification and only discard it on definitive account mismatch, and
  require `maximumAge: 600` on web callbacks
- pair custom portal credentials (custom ID requires custom secret, no builtin mixing),
  remove the never-read portal token Keychain write, single-flight portal test grants,
  retry portal 401 once through the lifecycle with an epoch guard, and clear portal
  weather cache on reset
- pass the refused Volvo token to the lifecycle for precise dedupe and skip the forced
  grant on restore when the live grant is already active
- stop counting manual-VIN fallback as a warm session and invalidate the resumable-session
  cache on every VIN write, including the plain setter
- harden Keychain presence mirrors for tests, delete corrupt Volvo bundles instead of
  throwing forever, and add memory-cache invalidation plus presence resync after deletes
- block resume while explicitly signed out, suppress replay of rejected passwords even
  when deletion fails, guard background email resolution by generation, and lift
  suppression only on explicit save or successful sign-in
- make clearing email or portal client-ID fields delete the stored credentials (VIN
  independent) instead of silent no-ops, and stop lighting "Configured" from unsaved
  draft secrets; keep mode toggles local until Save
- fix authenticate windows on menu-bar installs: floating frontmost sign-in window with
  spinner and load-failure handling, improved command-sheet anchor, 5-minute browser
  fallback and Volvo timeouts, debounced re-entrancy with restart feedback, strict
  Volvo callback validation, silent window-close cancel, and mapped Volvo errors
- put the remote-command authorization step in Settings → Accounts as well as under Remote
  Controls, beside the account session it depends on, and make Settings search find it by
  "authorize", "authorization" or "remote command": typing "authorize" previously matched no
  section at all, so the one step that unblocks remote commands was the hardest one to reach
- offer that authorization step on the refusal banner itself when a command is blocked for a
  missing grant, instead of a sentence telling the reader to go find a control in another
  section, and keep the banner up until it is answered or dismissed
- answer "Authorize Remote Commands" in the window instead of only through a system notification:
  the step is refused up front when the account session behind it cannot be refreshed, so the
  browser no longer opens for a grant that verification would throw away, and every failure of the
  flow now shows an alert saying which step failed and what fixes it instead of reading as a
  button that did nothing
- stop the live stream retrying a refused token exchange in the background all day: when the
  authorization refresh itself fails with an expired session, or the server refuses a second
  refreshed token, the stream now parks instead of cycling a 5 s retry and a 30 minute circuit,
  the footer marks it as needing a sign-in rather than as reconnecting, and scheduled polling
  keeps telemetry fresh until new credentials arrive
- report reduced-guard locking where the car advertises it instead of hiding it behind the
  Polestar 2 reference table, while keeping the control Volvo-only: the Polestar gRPC transport
  has no reduced-guard command, so offering it would only fail on send
- distinguish unspecified heater requests from explicit off values in the cabin overview;
  label them as requests and explain that automatic heating may differ
- prevent queued history, snapshot and activity writes from restoring erased vehicle data;
  keep recording paused for the affected vehicles until database and local cleanup finish
- retain legacy snapshots, charging baselines and command receipts when migration fails,
  and roll back partially written migrations before retrying
- make session-data deletion transactional and report local erasure failures separately
  from credential-storage failures
- preserve fresh snapshots during expired-cache cleanup and report SQLite read failures
  instead of returning partial results or exporting an incomplete backup
- stop stale charging planner evaluations after settings or vehicle changes, and bind
  automatic charging commands to the vehicle used to calculate the plan
- fetch missing historical electricity prices, retain recent history during daily refresh,
  and schedule price refreshes independently for each zone
- calculate tomorrow's electricity prices using Stockholm calendar days across daylight
  saving changes
- respect provider rate-limit deadlines when the Mac wakes or the network reconnects
- let newly enabled sustained alerts notify about ongoing conditions, and preserve their
  elapsed warning time across app restarts
- deduplicate charging anomaly alerts per vehicle and respect mute, notification permission
  and quiet-hours settings
- fix the Korean History formatting crash and restore damaged translations, including
  hidden-trip labels and counts, in every non-English locale
- cancel pull-to-refresh when the drag reverses or leaves the scroll top, and evaluate
  the final release position instead of a stale pull distance
- fix the extracted AppDelegate protocol conformance that failed concurrency compilation
- parse NUL-delimited Git paths correctly in the source-inventory check, including filenames
  containing spaces, newlines or non-UTF-8 bytes
- retain ambiguous battery field 12 as raw data instead of treating it as pack capacity;
  keep unverified breakdown fields, unknown usage modes and future battery tags inspectable
- keep Data Portal trip energy totals separate from energy used since charge, and retain
  raw battery fields when live stream updates replace diagnostics
- show Polestar battery, availability, target charge and amp limit as unknown when a gRPC
  reply is malformed or cut off, instead of a partial state that looks real
- skip unrelated URLs on the Polestar sign-in page instead of posting the password to the
  first match; the target must now be a same-host resume path
- reject a C3 discovery host that is not a plain domain name or has an invalid port
- keep the other car renders when one render in the image list has an unexpected field
- stop discarding Volvo charging data when `fuelType` is `NONE`; the energy endpoints are now
  queried for those cars, while the fuel read still runs so a combustion car loses nothing
- stop treating Volvo `UNSPECIFIED` as an active service or fluid warning
- require the Approved-permissions scope for Volvo engine start and stop, not only for lock and
  honk; the control could previously be tapped and then fail with a 403
- stop offering climate setpoints, windows, trunk and charging controls on EX30, EX90 and ES90
  that the public API cannot perform
- carry OTA capability data through snapshot merges instead of dropping it after one refresh
- budget Data Portal calls across the remaining UTC day, so the 120 s charging cadence no longer
  exhausts the 10 000/day quota before midnight and leaves the app dark until reset
- treat only `AUTHZ_VIN_UNAUTHORIZED` as revoked VIN access; a body-less 403 no longer arms the
  hour-long block that suppressed every other portal domain
- keep the VIN out of the Spotlight index and honour Screenshot Privacy Mode on the hero
  registration plate
- keep the odometer's 0.1 km precision instead of truncating the C3 metre reading
- retain unknown climate error codes in the raw field list while decoding the known ones
- restrict the range-based health estimate to battery-electric cars with a known model
  reference, instead of scoring plug-in hybrids and unknown models against a borrowed WLTP
  figure; a VIN-specific reference in Settings still covers trims the table never learned

### Changed

- keep the remaining Polestar `GetMyCars` tags inspectable as raw wire records; the Info raw
  field list drops the ten tags that now decode and keeps its other eighteen
- rename the Info capabilities disclosure to "Unwired Backend Fields", because those tags are
  decoded now and only lack a control; the specs climate list keeps the "Undecoded" wording for
  the tag the app schema still does not name
- give custom-tab icons descriptive VoiceOver labels in every supported language
- reject blank translations, mismatched format arguments and newly untranslated keys in
  localization checks; lower the regression baselines to the current translation backlog
- run UI, surface and localization-usage checks in CI and local CI, with regression tests
  for the validators and parallel packaging order
- wait for stream events and advance test scheduling explicitly instead of using fixed
  sleeps or polling in coordinator stream tests
- build the app before creating a DMG under parallel make; use `make package-dmg` in CI
  and release workflows to package an existing signed bundle without rebuilding it
- build every Polestar gRPC request and read every reply through one shared builder and
  frame reader; all calls now send `TE: trailers` and `grpc-accept-encoding: identity`
- look up the Polestar C3 host again every 12 hours, keeping the last working host if the
  lookup fails
- decode the Polestar battery message from a field table instead of a hand-written switch

### Removed

- the `charging/is-at-charge-location` read and everything built on it, including the Charge
  Location row and the "Here"/location pills. The backend answered `DATA_NOT_AVAILABLE` on
  every call for this car (323 of 323 reads in one day of diagnostics), so the poll only
  produced error traffic; the charge-location list it joined against is unchanged.

## [2.0.10] - 2026-10-19

### Added

^-

### Fixed

- retry transient stapler network failures

### Changed

^-

## [2.0.9] - 2026-10-19

### Added

^-

### Fixed

- retry transient notarization validation failures

### Changed

^-

## [2.0.8] - 2026-10-19

### Added

- add configurable electricity rates

### Fixed

^-

### Changed

^-

## [2.0.7] - 2026-10-19

### Added

^-

### Fixed

^-

### Changed

- test: make Volvo renewability setup deterministic
- chore(updates): publish v2.0.6 appcast

## [2.0.6] - 2026-10-02

### Added

^-

### Fixed

- keep vehicle preparation probes off the live network

### Changed

- Updated to 2.0.6
- chore(updates): publish v2.0.5 appcast

## [2.0.6] - 2026-10-01

### Fixed

- accept Volvo's app callback URI after the HTTPS redirect bridge so OAuth errors such as
  `invalid_scope` reach scope-recovery handling instead of being rejected as forged callbacks

### Changed

- use a thinner translucent material for the light-mode panel so more of the desktop shows
  through; dark mode keeps its regular material

## [2.0.5] - 2026-09-21

### Added

- classify pending Keychain consent (`errSecInteractionRequired`) as its own, parked state
  with its own message, instead of reporting it as a failed sign-in or storage error
- keep the first Keychain read of a launch off the main thread, so an unanswerable ACL
  approval can no longer hang the panel before it draws
- show a one-sentence verdict of what the car is doing (charging with its finish time,
  climate running) at the top of the Vehicle instrument, built only from reported signals
- offer Verify now on an acknowledged command receipt, which refreshes so the receipt can
  settle against a fresh vehicle reading
- place the Smart Charging Planner on the Controls tab by default (feature- and
  powertrain-gated as on Vehicle; a rearranged Controls tab keeps its own layout and gains
  the planner through Tabs & Cards)
- add a selected-trip detail line to the History overview's trip bars, pointer- and
  keyboard-reachable
- state which credential served a refresh: a snapshot the consumer Polestar ID session
  delivered on the Developer Portal's behalf is labelled next to its age
- drag card reordering as a real gesture: the dragged card tracks the pointer one-to-one
  from where the handle took hold, siblings part as it crosses them, and release settles
  it into its slot on the flick spring
- lift unselected chips (garage, climate presets, charge presets, schedule days) under the
  pointer, so every clickable answers the pointer before the click
- tick the pull-to-refresh control when a pull crosses its threshold; hysteresis below the
  line keeps a pull hovering at the edge from stuttering the haptic

### Fixed

- settle a tab swipe's page on the flick spring from wherever the drag left it, instead of
  snapping the offset back with no animation when the swipe lands where it started
- give the floating charging panel's close button a 24pt target and press feedback; it was
  an 18pt plain-styled icon that answered no press
- sweep the Info tab's refresh glyph forward on a cumulative angle instead of spinning it
  visibly in reverse when a refresh ended

### Changed

- stop the "Showing last-known values" banner from pinning forever: readings carried forward
  expire after seven days, so a domain the current provider can never serve (Developer
  Portal software and connectivity) ages out instead of holding the banner up indefinitely
- validate the fuel fill-up form inline and state what is wrong per field; Save was
  previously a silent no-op on invalid input
- draw no fake gauge on the Controls instrument map: the climate capsule filled a constant
  width and the charge blocks showed the target setting, not progress; the charge rail now
  fills only from real progress while actually charging
- state both retention horizons with real numbers on the storage card
- move the account card's decisions behind one model: connected, renewable and expired are
  classified from typed failure kinds instead of matched message text, and the credential
  draft lives with the sheet that edits it instead of a process-wide store, so typed
  secrets no longer outlive the Settings window
- route every History surface through one workspace: dashboard loading, capacity, edits and
  exports reach the history ledgers through a single interface, and no panel view holds the
  database directly any more

### Changed

- localize the App Intents surface: titles, parameters and dialogs now have keys in every
  locale, AppShortcuts.strings exists for all sixteen languages (Swedish and German
  translated; other locales keep English entries where translation is still pending)
- add `Scripts/audit-l10n-literals.mjs` with a committed baseline, so new user-facing
  strings cannot ship without an English key again; 322 pre-existing unkeyed literals are
  recorded there for retirement
- settle the pull-to-refresh chip's collapse on the flick spring, the gesture-carried
  spring, rather than a fixed fade
- roll the climate target temperature between steps like every other value on the panel

## [2.0.4] - 2026-09-18

### Added

- make Vehicle's lock, climate, and charging status cells quick controls backed by the same
  capability, confirmation, and in-flight command gate as the Controls tab
- add semantic motion to Vehicle quick controls: immediate press feedback, rotating in-flight
  acknowledgement, lock morphing, active climate fan motion, and a restrained charging pulse
- refine the Vehicle instrument with separately scaled values and units, baseline-aligned
  telemetry, charge-target rail context, semantic battery states, and rolling updates
- wire the award concept into all four production destinations at the default panel width:
  Vehicle instrument, Info passport, History period instrument, and spatial Controls
- use cached factory vehicle artwork in the new focal compositions, with the model silhouette as
  the no-image fallback
- replace the Controls twin-ring layout with a climate / vehicle-lock / charge-target cockpit
- make the header responsive: labels at Standard and wider, all four icon destinations at Compact
- add a resizable desktop Settings window with persistent sidebar navigation
- redesign the panel as a live instrument
- surface consumer identity, truthful 404s and timer offsets
- surface portal schedules, climate faults and charging estimates
- unify polestar sign-in credential selection
- display usage mode tire delta and trips
- expand portal models and trip mapping
- add eu data act telemetry and controls
- add data portal fixtures and fix tests
- expand Polestar Developer Portal support
- add account id header and live portal tests
- add polestar developer portal provider

### Fixed

- stop expanded charging curves from clipping their endpoint glow and hover content, give the
  plot a readable height, separate its metric picker from the title, and remove duplicate quality
  metadata from the session details
- lazily build History sections so off-screen charts no longer burden every scroll frame
- replace the decorative rail beneath the factory car with a compact state badge in the vehicle header
- harden snapshot merging and command confirmation
- add force-login path for polestar command sign-in
- make polestar augmented session and fallback resilient
- fix charger status and expand v2 states
- rethrow primary error on fallback fail
- support augmented mode in session resume
- fix steering heat default and departure
- clean duplicate tooltip and add a11y hint
- refine control sizes and tab drag metadata
- mark updater delegate methods nonisolated
- synchronize climate button gate with command
- default wire temperature to 22C for auto climate

### Changed

- simplify Vehicle into an at-a-glance surface by moving its duplicate More detail into Info
- reduce the Hisingen header mark and wordmark so navigation owns the limited popover width
- keep the menu-bar dropdown compact with four primary tabs and one Settings launcher
- make battery the sole primary Vehicle figure, keep range deliberately secondary, group both
  readings to the car's right, and keep the charge target with the charging rail
- test: create the renders directory the data-portal render refreshes
- docs: add AGENTS.md and DESIGN.md
- chore(l10n): add portal wiring strings to all locales
- docs(docs): update polestar developer portal url
- docs(changelog): update polestar data portal notes
- test(tests): add polestar 2 e2e test and sendable fixes
- test(tests): update decode verification target
- docs(docs): update 2.0.3 changelog with climate fix

## [2.0.3] - 2026-09-17

### Added

- **Polestar Developer Portal (EU Data Act M2M) integration.** Dedicated machine-to-machine integration using credentials from the official Polestar Data Portal (`data-portal.polestar.com`).
  - **Two-tier primary with fallback architecture**: `PolestarDataPortalAPI` serves as the primary data provider for all 15 vehicle endpoints (battery, charging, odometer, location, exterior, health, climate, and pre-cleaning), with automatic transparent failover to consumer Polestar ID credentials upon rate limiting (HTTP 429), token expiration, or upstream outages.
  - **Augmented dual-stack mode**: Combines official EU Data Act high-precision telemetry with consumer Polestar ID remote actuation commands for door locks (`lock`, `unlock`) and visual alerts (`flashLights`).
  - **Isolated credential management**: Developer credentials (Account ID, Client ID, Client Secret, OAuth Bearer tokens) are isolated in separate Keychain storage from consumer Polestar ID credentials, enabling seamless switching between connection modes without credential conflicts or session invalidation.
  - **Live connection testing & vehicle linking guidance**: Dedicated "Test Connection" button verifies token issuance and vehicle discovery, guiding users when an account is authenticated but pending VIN linking in the portal.
  - **Daily quota tracking**: Built-in tracking for the portal's 10,000 requests/day quota with UTC calendar rollover and live meter display in Settings.
  - **Official OpenAPI 3.1.0 specification & documentation**: Bundled complete OpenAPI schema and step-by-step onboarding guide (`docs/api/polestar-developer-portal.md`) with co-located portal screenshots for landing, API credentials overview, and M2M key management.
  - **Build-time secret injection tooling**: `Scripts/inject-secrets.sh` obfuscates developer credentials and compiles fallback accessors in `BuiltinPolestarSecrets`.

- **EU Data Act telemetry and smart energy expansion.** Complete integration of all telemetry fields and remote charging management capabilities from the official Polestar OpenAPI 3.1.0 specification:
  - **Battery & Smart Energy**:
    - Bidirectional / V2X power sharing monitoring (`isBidirectionalChargingEnabled`) with vehicle-enforced `minimumSoc` discharge thresholds.
    - Dynamic spot-price optimization indicators (`isOptimizedChargingEnabled`, `availableOptimizedCharging`).
    - Milestone charging duration estimates for departure readiness (`estimatedChargingTimeMinutesToMinimumSoc`) and target distance (`estimatedChargingTimeMinutesToTargetDistance`).
    - Cold-weather battery discharge limits (`dischargeInfo.powerLimit`, `energyAvailable`, and `energyAvailableIncrease` restored once warm).
    - DC fast-charge preconditioning tracking (`manualPreconditioning` running status, countdown timer, and unavailability reason).
    - 3-way drive cycle energy breakdowns (driving, climate, battery conditioning, other) across automatic drive, since last charge, and manual trip meters.
    - "Charge Now" remote override status and schedule resumption (`/charging/charge-now` and `/charging/override-charge-timer`).
  - **Climate & Air Quality**:
    - Multi-zone seat heating status across all 4 seating positions (`requestedFrontLeftSeat`, `requestedFrontRightSeat`, `requestedRearLeftSeat`, `requestedRearRightSeat`) and steering wheel heating.
    - Live cabin thermal delta tracking comparing interior compartment temperature against requested setpoint with active ventilation mode.
    - Precision PM2.5 particulate air quality gauge (`measuredParticulateMatter25` in µg/m³) with air cleaning cycle completion and validity tracking.
  - **Diagnostics & Vehicle Health**:
    - 38-point precision exterior lighting inspector mapping all lamp failure warnings in `lightWarnings` into vehicle health details.
    - Factory recommended tyre reference pressure comparison (`frontTyresReferencePressureKpa`, `rearTyresReferencePressureKpa`) displaying exact pressure deviations.
    - 12V low-voltage auxiliary battery warning tracking (`lowVoltageBatteryWarning`).
    - Service countdown tracking for operating hours, days, and distance (`engineHoursToService`, `daysToService`, `distanceToServiceKm`).
  - **Trip Computers & Navigation**:
    - Sub-kilometer high-precision odometer (`odometerMeters`).
    - Triple trip computers (manual, automatic, and since last charge) with corresponding average speeds.
    - Altimeter elevation (`altitude`), ground speed (`speed`), and compass heading (`heading`).
  - **Closures & Geofencing**:
    - Charge flap open warning (`exterior.tankLid`), sunroof closure state (`exterior.sunroof`), and vehicle alarm state (`exterior.alarm`).
    - Recognized charging location presence and dwell tracking (`is-at-charge-location`, `locationId`, `arrivedAtTimestamp`).
    - Vehicle operational usage mode tracking (`availability.usageMode`).
  - **Direct M2M Remote Actuation**:
    - Direct REST API actuation for climate (`startClimate`, `stopClimate`), cabin air purification (`startPreCleaning`, `stopPreCleaning`), target state of charge (`setChargeTarget`), current limits (`setAmpLimit`), schedule override (`startChargingOverride`, `stopChargingOverride`), charging schedules (`setGlobalChargeTimer`), departure timers (`setClimateTimer`, `deleteClimateTimer`), and saved charge locations (`createChargeLocationAtCar`, `updateChargeLocationAlias`, `updateChargeLocationAmpLimit`, `updateChargeLocationMinimumSoc`, `setChargeLocationOptimisedCharging`, `deleteChargeLocation`).

### Fixed

- **Polestar 2 remote climate actuation.** When starting preconditioning on Polestar 2 (where cabin temperature is vehicle-managed), the remote command now explicitly provides the 22.0 °C comfort default on the wire. Omitting the temperature field previously caused the vehicle's climate control module (CCM) to quietly drop the command, leaving the cabin unconditioned while optimistic UI state masked the refusal.

- **Climate card button gating & overlay synchronization.** The Start Climate button's disabled state and in-flight spinner overlay now track the actual command being dispatched rather than the probe command, keeping the button interactive and showing clear in-flight progress.

- **Sparkle updater Swift 6 concurrency.** Conformed `UpdateService` to `SPUStandardUserDriverDelegate` with `nonisolated` delegate methods to prevent protocol isolation errors under Swift 6 strict concurrency.

- **Web sign-in window teardown.** Cleaned up WKWebView and window references upon dismissal to prevent retained views during re-authentication.

### Changed

- chore(updates): publish v2.0.2 appcast
- test: serialize the suite at every gate, not just ci.yml

## [2.0.2] - 2026-09-16

### Added

- **Polestar 3 and Polestar 4 owners see their own car in the doors and tyres cards.** Both
  drew the Polestar 2 outline, so the panels, windows, wheels and lamps lit up wherever a
  Polestar 2 has them — the wrong car, and further off the more the two differ. Each model
  now carries its own silhouette and its own geometry read off that artwork: the doors,
  windows, hood, tailgate and charge flap follow its own panel lines, the glass roof its own
  roofline, and the tyre rings and lamp glows sit on its own wheels and lights. The three
  outlines are drawn at a matched size, so switching cars no longer changes how large the
  car is in the card. Polestar 1, 2, 5 and 6 and every Volvo keep the outline they had.

- **Tabs & Cards: every card is now the reader's to place.** A new Settings pane
  (Settings → Tabs & Cards) lists every card, section and banner in the app, per tab,
  and lets each one be switched off, moved — by button or by dragging it onto another
  card — or removed. The order the pane shows is the order the tab draws, and the
  shipped tabs read the same layout record, so what Settings shows is what the panel
  draws.

- **Tabs of your own.** Build a tab from anything in Hisingen: name it, pick an icon,
  and add cards from any of the shipped tabs — the charging card beside the lock
  controls, the render beside the tyre schematic. Cards are drawn by the same views
  the shipped tabs use, so a card behaves and looks the same wherever it is placed.
  Cards that own a tab's own state (the History charts, the Info section bars) stay on
  the tab that gives them that state, and are named as such instead of silently
  missing.

- **Shipped tabs can be hidden.** Any of Vehicle, Info, History and Controls can be
  hidden from the tab bar; Settings is always there, because it is where the list is
  managed.

- **Card switches double as data switches.** A card's own setting is a feature the
  provider fetch already consulted, so switching a card off is also the instruction to
  stop requesting the telemetry behind it — but only once no card the reader can still
  see needs that reading, and never for a reading they switched on by hand. Switching a
  card back on resumes the fetch, and the app is told the feature selection moved rather
  than guessing.
- An installation that predates this reads its existing feature toggles once as its
  starting layout, so a card that was already switched off does not reappear. From
  then on the layout is the reader's, and the feature list no longer moves cards.
- A card shown while its reading is switched off is labelled **Data off** in the pane
  with the reason, instead of drawing empty with no explanation.
- A tab emptied on purpose stays empty. "Hide All" switches the cards off where they
  live rather than discarding the arrangement, so "Show All" is one click away and a
  tab you arranged yourself never has cards reappear in it that you did not put there.
  A tab you have never rearranged does keep receiving cards added in later versions.

### Fixed

- **Cards no longer render as a black field in dark mode.** A card was filled with the canvas
  — the panel's own colour — so in a dark appearance the cards, the panel and the desktop
  behind them composited into one near-black surface, and only a hairline said where a card
  ended. A card is a raised surface now: lifted toward white in the dark and off the tinted
  canvas in the light, with the chip fill inset from it in turn. The contrast check models the
  card surface it actually renders on rather than the canvas it used to sit on, and covers
  both appearances for every theme.

- **The footer gear no longer kicks the panel back to another tab.** Settings was reachable
  two ways at once — a controller-owned mode and a tab — and the two could disagree: with the
  Settings tab already selected, tapping the gear flipped the mode off and the panel fell back
  to whichever tab was stored behind it. Settings is one tab now, and every route to it (the
  tab, the gear, `⌘,`, the menu-bar item, a sign-in that ends inside Settings) writes that one
  selection, so the two cannot disagree. Backing out returns to the tab Settings was opened
  over.

- **Settings draws the same header navigation as every other tab again.** The Settings
  screen replaced the panel's tab bar with a header of its own — a back button, a centred
  title and a close button — so the one navigation a reader had learned disappeared the
  moment they opened Settings. Settings is a tab like the others now: the tab bar stays on
  screen and marks the current tab exactly as it does everywhere else. Settings keeps its
  own header only before sign-in, where there is no tab bar to leave by.

- **The card list in Settings → Tabs & Cards no longer appears twice.** The card rows were
  rendered once by the tab's controls and again by the page below them.

- **A rejected password no longer replays on every launch.** With a password saved, Hisingen
  offered it again at each launch even after the sign-in service had refused it, because the
  "can resume" flag counted any stored password as a way in. A credential the IdP actually
  rejects is dropped now, so the app asks instead of repeating a failed sign-in against
  PingFederate's per-client attempt budget. A transient refusal — a 5xx, a timeout — still
  keeps the session, so an outage never costs you a sign-in.

- **A restriction learned on one car no longer switches off the same reading on another.**
  Volvo stand-downs were recorded under the endpoint alone, so a vehicle that answered
  "region restricted" for, say, the environment reading made Hisingen skip that reading on
  every other car in the garage for the rest of the stand-down. It is scoped to the vehicle
  that earned it now.

- **One slow vehicle service no longer holds up the whole refresh.** The PCCS readings are
  optional, and a hung one was allowed the full ten-second session budget before giving up;
  they now give up at six, and that service stands down instead of every other reading
  waiting on it.

- **The C3 discovery fallback is no longer recorded as a failure.** Every launch wrote one
  error for a request that then succeeded: the version-shape rejection that makes Hisingen
  fall back is the fallback working, not a fault. It is classified as expected now, so a
  support export shows the failures that actually matter.

### Changed

- **Authorizing remote commands no longer leaves a browser tab behind.** The sign-in for
  remote commands now runs in a system browser sheet that dismisses itself the moment the
  grant is issued, instead of opening a tab you had to close yourself. It is the same
  Polestar sign-in page, still loaded outside Hisingen, so the app never sees the Polestar
  ID password, and it shares the browser session you already have — which is why a sign-in
  you have already completed finishes in a blink. Declining the sheet is not treated as a
  failure, and if the sheet cannot be presented at all Hisingen falls back to opening the
  page in your own browser as before.

- **Settings is one entry point again.** The Settings tab in the tab bar and the gear
  in the footer now take the same path into Settings and the same path back out, so
  neither can leave the panel in a state the other cannot leave.

- **The section row inside Settings reads like the tab bar.** The destinations
  (All, Accounts, Appearance, …) wore accent-filled pills of their own; they now use the
  tab bar's icon-and-label treatment, its ink emphasis and the same indicator moving under
  the current section, so the two navigation rows speak one language. The row still
  scrolls, so no section label is truncated at the narrowest panel width.
- Switching a card off releases its reading only when nothing else you can see needs
  it, and a reading you switched on yourself in Settings → Features is never taken
  away by moving a card. When a card's reading is released, Hisingen tells the rest of
  the app the feature selection moved, so notifications, update checks, the charging
  planner and the live stream re-configure instead of running against a selection that
  no longer exists.
- The Vehicle tab's two side-by-side rows follow the layout: hiding or moving one of a
  pair no longer leaves a card trying to share a row with something that is not there.

- **Diagnostics name the failure rather than the code.** A non-zero gRPC status now keeps
  its status and the server's own message next to a stable operation name, the token
  endpoint's OAuth error code is recorded without retaining the response body, a request
  that never reached the server is marked as a transport failure instead of a missing
  status, and older entries report where their version is unknown. Existing archives still
  load, and the export carries a schema version.


## [2.0.1] - 2026-09-13

### Added

- **First-run setup pass.** The first successful sign-in now opens a one-time
  "Set up Hisingen" pass instead of dropping the user straight onto the dashboard.
  It offers two quick-setup presets, *Enable All Safe Features* (recommended) and
  *Enable Remote Controls* (with an explicit confirmation spelling out what remote
  features can change), plus the one-time Polestar remote-command browser
  authorization, reachable from the same screen. Everything it touches can be
  changed later in Settings → Features. Completing (or skipping) the pass is
  remembered; the flag deliberately stays out of the settings archive, so an
  archive restored on a new Mac is a first run there and sees the pass. An install
  that upgrades with session material already on the Keychain counts as past the
  pass, and a popover closed mid-pass reopens onto it instead of skipping it.

- **Start Cabin Pre-Cleaning from Shortcuts.** The new App Intent dispatches through
  the normal command path, so a vehicle without the pre-cleaning capability answers
  with the same refusal the in-app control gets.
- Refreshing from Shortcuts no longer rides the remote-command pipeline. A refresh
  intent gets its own action, and one firing before composition has finished reports
  that instead of waiting on a handler that would never arrive.

### Changed

- **The remote-command internals were deepened around one descriptor table.** Every
  fact a command needs (which display field its optimistic result owns, which
  telemetry reading proves it, which conflict group it supersedes in, what its
  optimistic patch writes) is declared once, and the optimistic patch, telemetry
  confirmation, receipt supersession, and presentation logic all read the same row.
  Adding a command becomes one table row instead of coordinated edits across four
  files.

- **Command receipts have a single ledger owner.** The pending-receipt records,
  confirmation deadlines, suspension across sleep and brand switches, relaunch
  restore, timeouts, and persistence moved into one module. Receipts for a vehicle
  that is not the currently selected one are recorded under that vehicle's VIN by
  the same ledger instead of hand-written persistence in the app shell, so they
  survive relaunch and supersede correctly when that vehicle is selected later.

- **Vehicle state snapshots merge per cluster.** Each snapshot (energy and charging,
  identity, maintenance and health, freshness, trip computer, fuel system) carries
  its own merge and freshness policy, and the in-progress charging-sample buffer
  lives with the energy snapshot instead of inside the state-wide merge. Encoded
  state is unchanged; older persisted snapshots decode as before.

- **Live streaming sits behind one engine.** The connection task, reconnect loop
  with backoff and circuit breaker, authorization recovery, and stream metrics moved
  out of the refresh coordinator, whose hand-maintained reset lists could (and did)
  drift apart. Switching vehicles now fully resets stream state.

- **History tables page through one shared section.** The six hand-wired pagers
  (trips, fuel, charging sessions, command log, air-cleaning, observed changes)
  collapsed into one paginated section that owns page state, display-safe clamping,
  and the footer. Behavior is unchanged: filter edits, period switches, and fresh
  data return a list to its first page, and a shrinking list never shows an empty
  page.
- Vehicle weather now comes from a dedicated Open-Meteo client instead of an HTTP
  call buried in gRPC capability plumbing; Polestar's own weather reports share its
  WMO code table.

- **History loading does less work for the period on screen.** Dashboard queries now
  apply their comparison horizon in SQLite, trip derivation has a 12,000-row input
  ceiling, and presentation aggregates are prepared away from the main actor. Filter
  edits reuse the loaded dashboard instead of querying the database again.

- **Snapshot persistence is bounded and no longer occupies the main actor.** One
  serial writer keeps only the newest pending observation per VIN while preserving
  vehicle order. SQLite dashboard reads use a separate WAL read connection, so a
  history write does not make the History tab wait for the writer handle.

- **Live updates keep the popover's SwiftUI root in place.** Telemetry now updates one
  observable snapshot instead of replacing the hosting controller's root view.
  Identical stream frames are discarded, and presentation comparisons use image
  identity and byte counts instead of comparing the image data itself.
- Background garage scans request only the fields used by fleet cards and warning
  badges. Vehicle images, location, weather, trip meters, software, and command
  capabilities remain part of the selected vehicle's interactive refresh.
- Vehicle images now use SQLite as their single durable cache. Legacy cache files
  migrate after a successful database write, while image persistence, PNG conversion,
  and exports run on utility tasks.
- Refresh admission, trip segmentation, command confirmation, and local-data erasure
  each have one owner with focused tests. Settings database maintenance now performs
  long-running SQL work away from the main actor and keeps SQLite, preference mirrors,
  and the in-memory image cache in a defined order.

### Fixed

- The Charging Planner posted its cheap-window banner once a minute instead of once
  per window. When charging immediately is the cheapest option, the recomputed plan
  starts at "now", so its start slid a minute forward on every planner tick and the
  notification dedupe, which compared stored plan starts, never matched. The dedupe
  now remembers when the last announced window ends and stays quiet until a plan
  begins at or after that moment, so each cheap stretch earns exactly one banner.
  The banner's lead time is also user-settable for the first time: the previously
  hard-coded fifteen minutes is now a "Lead Time" picker under the window
  notification toggle (at window open, 15 or 30 minutes, or 1 hour before).
- Controls could disagree with command dispatch during a brand switch. Availability
  was decided through two wirings of the capability gate that sourced the brand
  differently (Settings preference versus live session), so a control could appear
  enabled and then be refused, or vice versa, in the window while a brand switch
  rebuilt the session. Both now answer through one gate fed by the live session's
  brand: a dimmed control always means dispatch would refuse it too.
- Battery level colors now share the same critical, low, charging, and nearly-full
  thresholds across the menu bar, hero gauge, charging panel, and status cards. A
  critically low battery stays critical while plugged in instead of turning green.
- Capacity calculations now identify the source they actually use. State-of-health
  prefers a VIN-specific override, then a provider-reported reference, then the model
  table; charging-energy and cost estimates use the override or stable model reference
  and are no longer shifted by partial provider capacity values.
- Remote-command audit rows now use the time dispatch began, and receipts for a
  non-selected vehicle pass through the same confirmation clock and ledger as receipts
  for the vehicle on screen.

## [2.0.0] - 2026-09-12

Version 2.0 changes what a remote command means: Hisingen no longer takes the
provider's "accepted" at face value; it waits until fresh vehicle telemetry proves
the requested outcome before calling a command confirmed. The old spot-price
recommendation is reworked into an opt-in Smart Charging Planner, the battery-health
estimate is replaced by one auditable calculation, the vehicle state model is
reorganized into named clusters, and two provider integrations that never worked in
practice are gone.

### Added

- **Smart Charging Planner** (opt-in feature, replaces the old spot-price card). It
  fetches Swedish day-ahead spot prices (elprisetjustnu.se, zones SE1 Luleå – SE4
  Malmö) and shows the cheapest contiguous whole-hour window that covers the energy
  still needed between the current battery level and the set charge limit, with the
  window's average price, the price of charging right now, and the estimated saving.
  The planner works with both hourly and quarterly price series, always recommends
  whole hours, and hides itself entirely once the battery is at the limit.
  - Prices are fetched once a day any time after 14:15 Stockholm time (when tomorrow's
    file is published), covering today plus tomorrow. The series persists in the SQLite
    database, so a relaunch mid-day serves from disk without touching the network;
    concurrent requests share one fetch, and a late publication is retried a bounded
    number of times during the evening instead of waiting a full day.
  - New Settings card picks the price zone (defaults to SE3, so a first run is one tap
    away) and the charger output used to turn missing energy into whole charging hours
    (1–250 kW, default 7.4 kW). While the car is charging, the live rate is used
    instead. When the vehicle reports a GPS position, Settings suggests the
    approximate zone from its latitude: a one-tap "Use" hint, never an automatic
    assignment.
  - The card tells "tomorrow's prices arrive after 14:15" apart from "this charge is
    longer than the whole price outlook" instead of showing a generic failure, and a
    48-hour price outlook chart shades each interval by cost with the planned window
    highlighted. A footnote shows when prices were fetched, and a hint appears when
    the car carries its own charging schedules the planner does not use.
  - Needed energy includes an estimated AC charging-loss factor, so recommended hours
    and cost figures reflect grid-side energy, what the meter actually sees.
  - Optional notifications: one banner per planned window (from 15 minutes before it
    opens until it ends, respecting quiet hours, with a "plug in" variant when the
    car is unplugged), and an opt-in daily banner when tomorrow's prices arrive,
    including the cheapest hour.
  - **Auto-start (separate explicit consent).** When enabled, Hisingen sends the same
    start-charging command as the Controls tab while the planned window runs, and only
    when the vehicle is plugged in, not already charging, and below its charge limit,
    and only while the Charging Controls feature is on. Auto-start is not part of any
    bulk-enable action and never transfers through a settings archive.

- **Market-price session costs.** Completed charging sessions are priced against the
  actual spot price of every interval they covered (charging power integrated across
  price slots, split at rate boundaries, scaled to the session's authoritative energy),
  backfilled after each daily price fetch, and shown as "Market Price Cost" on the
  session row next to the tariff estimate. Sessions outside the price coverage stay
  uncosted rather than being priced with invented rates; spot prices exclude taxes and
  grid fees, and the database migrates legacy installs to the new column on first
  launch.

- **Climate commands confirm from telemetry.** Start/Stop Climate receipts are
  confirmed when a fresh climate-status reading shows the requested state, and hidden
  once confirmed because the climate activity itself is the durable confirmation.

- **Acknowledged, a new receipt outcome for providers without telemetry proof.** When
  a provider accepts a command but exposes no reading that could verify it (currently
  Volvo's climate status), the receipt finishes as *acknowledged by the vehicle
  service* rather than silently polling until timeout.

- **Nothing the Polestar backend sends is silently dropped.** Every `GetMyCars` wire
  field Hisingen has not decoded, top-level or nested (shown as "Field 35.5"), is
  retained raw and listed under a new "Undecoded Backend Fields" disclosure in the
  capability inspector, mirroring what the battery parser already did. The same
  retention now covers the climate-status fields Hisingen reads but has not decoded
  (surfaced in the same disclosure on the Interior & Cabin card) and the
  availability frame's timestamp plus its undecoded field, retained on the identity
  snapshot.
- Factory content codes (paint, wheels, trim groups) are decoded from the `GetMyCars`
  content-code string and shown in the equipment details and Factory Passport.
- Climate sessions now carry their real start and end times (wire fields 14 and 16);
  a running session shows "Session Started" and "Cycle Ends" rows on the Specs card.
- Air-quality readings carry when the cabin air was last *measured* (wire field 2,
  verified live: the sensor also samples on vehicle wakes, not only during
  purification), shown as an "Observed" row and distinct from the frame report time.

- **Charging sessions carry their market-price cost.** Every recorded session is
  priced against the hourly spot-price series for the configured zone: recorded
  charging power is integrated per interval and priced at that interval's rate, then
  scaled to the session's own energy figure. Sessions are priced by a backfill pass
  once price coverage reaches them; historical day files are fetched lazily,
  bounded to the seven most recent uncovered days, and a session the price series
  does not fully cover stays uncosted rather than being priced with invented rates.
  The session detail shows "Spot Cost" as a clearly-labelled estimate next to the
  flat-tariff "Estimated Cost", and the session summary prefers the spot figure.

### Changed

- **The command-receipt system was rebuilt end to end.**
  - `RefreshCoordinator` is the single owner of every receipt's lifecycle from
    awaiting through acknowledged, confirmed, or timed out. Confirmation is
    state-driven: a 2-second first check, then a 3-second targeted poll or stream,
    exact cadence, no jitter, for at most five minutes.
  - Only provider-authored state is persisted, entered into history, indexed for
    Spotlight, or used as notification evidence. Optimistic command values now live in
    a separate display projection that is rebuilt on every refresh and cleared on
    relaunch, instead of being patched into the stored snapshot.
  - Receipts freeze their target: the VIN and provider captured at approval stay fixed
    until the command finishes, even if the visible vehicle selection changes, and a
    dispatch for another vehicle is stored under that VIN rather than leaking into the
    active one.
  - Opposing commands share a conflict group, so sending Stop Climate supersedes a
    pending Start Climate (and likewise for locks, windows, tailgate, pre-cleaning,
    charge target, and more) instead of leaving two receipts racing each other.
  - Multiple commands in flight keep independent receipts with their own deadlines,
    dismissal, and relaunch behavior. Receipts are stored per VIN, survive relaunch
    without resending, resume their remaining confirmation window, and are restored as
    timed out when the deadline passed while the app was closed.
  - Confirmation selections bypass the normal 15–90 second capability caches, which
    otherwise kept answering confirmation polls with the pre-command value.
  - Diagnostic exports include every receipt's state, audit correlation IDs are
    written through to the SQLite command log, and the unified log records each
    lifecycle step.

- **Shortcuts, deep links, and menu-bar actions target vehicles directly.** A command
  from Shortcuts or a `hisingen://` link resolves and prepares its named vehicle
  through one awaited boundary (up to 30 seconds) instead of a racy select-then-send,
  and reports "Command accepted; waiting for the vehicle to report the result"
  instead of claiming the outcome. The menu-bar lock and resume-schedule actions send
  against their own vehicle without switching the selection.

- **Calendar preconditioning awaits the dispatch outcome.** A deferred command (for
  example, no session yet) leaves the occurrence scheduled for retry instead of being
  consumed, and a refused one is consumed with the reason recorded.

- **Notifications no longer react to command echoes.** The optimistic display
  projection cannot advance transition baselines or post alerts, a pending Start
  Climate cannot trigger a stray "Climate stopped", and a climate stop now requires
  two consecutive vehicle-timestamped readings before notifying.

- **Battery state of health is one auditable number:** the vehicle-reported range at
  100% charge divided by the configured WLTP range. Hisingen remembers the result and
  updates it only after another 100% reading. The multi-signal weighted estimate and
  its smoothing are gone. Range estimation needs to be in Standard and not dynamic in car for this to be as close to accurate as possible

- **The vehicle state snapshot is organized into named clusters** (identity, energy
  and charging, exterior, health, and snapshot freshness) with the vocabulary
  documented in the glossary, replacing flat struct sprawl.

- **The main SwiftUI screens now compose dedicated card views.** Vehicle status,
  remote controls, and Settings cards moved out of `VehicleTabView`,
  `ControlsTabView`, and `SettingsView`. Each extracted Settings card owns its local
  draft state and validation, while `PreferenceBinder` remains the shared path for
  persisted preference writes and change notifications. Control drafts and command
  gating now live beside their cards; command receipts, unavailable-feature states,
  registration badges, and charging-history export are reusable components. Card
  order, availability rules, command behavior, and displayed data are unchanged.

- **The charging bar's motion is now a particle flow, not a loading sweep.** While
  the vehicle actively charges, the filled section of the battery gauge carries a few
  small GPU-driven light points (a Core Animation emitter, ~4 visible at a time) that
  drift left → right toward the charge edge and fade out, over a faint dark-to-bright
  gradient in the fill, with a slow breathing glow at the edge, replacing the white
  highlight that swept the whole filled bar like a generic loading indicator.
  Particles are clipped exactly to the filled portion and can never render into the
  unfilled remainder; the flow drains and fades within ~0.3 s when charging stops;
  100 % settles into a static bar with a single brief completion pulse; a connected
  but paused vehicle stays fully static; and Reduce Motion (and the flat Polestar
  theme) disables all motion for a plain bar. SoC calculation and bar layout are
  unchanged.

- **Tyre presentation on iTPMS vehicles (Polestar 2 and other warning-only cars)
  reflects an owner decision:** an unflagged reading *is* the all-clear the system can
  give, so quiet tyres now render green "OK" instead of a neutral "unknown", while a
  TPMS hardware fault gets its own distinct warning state.
- Charging-settings confirmations poll faster: the first check lands 2 seconds after
  the command and the targeted repeat runs every 3 seconds (previously 12 and 15).
- C3 host discovery requests the version-dependent document with the v2 Accept header
  first and falls back to v1 on any version-shape rejection, so a future removal of
  the v1 document cannot take vehicle telemetry discovery down with it.

- **Custom menu-bar icon set.** The SF-Symbol glyphs are replaced by the bundled
  Hisingen artwork (`menubar-hisingen-*.png`, downscaled from the `icons/` originals):
  a car front that picks up a plug cable, charging bolt, completion checkmark,
  preconditioning airflow, or warning triangle, plus a dedicated glyph for offline or
  stale data. Glyph choice follows the existing priority machine (warning → charging →
  completion → climate → plugged-in → normal; a remote command shimmers the current
  glyph instead of replacing it), warnings now surface even with Charging details
  turned off, and the artwork renders as template images so it adapts to light and
  dark menu bars. "Tint menu bar icon" recolors the whole glyph using the same rules
  as before (green while charging, orange when low or warned, accent otherwise).
  Combustion-only and engine-running hybrids keep their fuel-pump/engine SF Symbols,
  the Settings preview shows the new artwork, and a matching SF fallback keeps the
  menu bar populated if the resources are missing.

### Fixed

- Active climatization sessions could render as "Ventilating": the climate parser
  read wire field 6, an unresolved activity marker (3 while idle, 2 during a
  verified live heating session), as a ventilation flag. A running session now
  classifies as active, heating, or cooling from the reported and requested
  temperatures instead of the unknown enum.
- Confirmation polls could read stale pre-command values from capability caches (for
  example, the charge target kept reporting the old percentage with a fresh local
  timestamp). Confirmation selections now bypass those caches entirely.
- Empty VDMS discovery results no longer replace vehicles returned by primary
  discovery, and the merged record keeps the primary source's authoritative fields
  (PNO34, structure week) instead of losing them.
- Command receipts survived neither refreshes nor suspension reliably; they can now be
  dismissed without reappearing when the tab is rebuilt, tolerate up to two seconds of
  provider timestamp skew while still rejecting older telemetry, and use injectable
  time sources so deadlines behave deterministically in tests.
- A climate-status reading without its own vehicle timestamp (ParkingClimatization
  carries none) is now stamped with the fetch time so freshness checks treat it as the
  fresh observation it is.

### Removed

- The old always-on spot-price recommendation card and its service, replaced by the
  opt-in Smart Charging Planner described above.
- The Chronos Vehicle Errors integration. Its server-streaming endpoint requires the
  command client but did not produce a response frame during live verification, so it
  only generated authorization failures and backoff noise.
- The unsupported VDMS factory-option fields for exterior colour, upholstery, wheels,
  and packages, which the backend no longer returns reliably.
- Six dead verification and release scripts removed after an audit confirmed nothing
  references them: `bump-version.sh` (superseded by the version bumping in
  `release.sh` and `auto-release.sh`), `verify-release-1.2.5.mjs` (pinned to one
  released version), `verify-settings-overhaul.mjs` (still asserted pre-overhaul
  behavior), `verify-polestar-features.mjs` (every assertion it made is already
  covered by `PolestarFeatureWiringTests` in the CI suite), and
  `verify-polestar-live-data.mjs` plus `verify-updater-package.sh` (one-off checks
  for work that has since shipped). The coverage audit and live-decode verifiers
  referenced by the current acceptance gates are untouched.

## [1.3.5] - 2026-09-10

### Added

^-

### Fixed

- run auto release on macOS
- only apply skip release to HEAD commit
- pass the tag explicitly to the publish action [skip release]
- keep the Sparkle private key file in its native base64 format [skip release]

### Changed

- chore: checkpoint current work before vehicle state refactor
- chore(updates): publish v1.3.4 appcast

## [1.3.5] - 2026-09-10

### Fixed

- Remote controls re-render again after a successful command: the coordinator
  extraction had dropped the optimistic state patch, so the fan animation, Start/Stop
  Climate button, lock icon, and charge-target slider kept showing the pre-command
  state until a later telemetry refresh carried the car's answer. A successful command
  now patches the visible state immediately and holds it against stale telemetry for
  90 seconds via `optimisticCommandLockUntil`, which the merge logic already honored.
- The restored patch corrects two quirks the pre-refactor code had: a trunk-only
  unlock no longer claims the car is centrally unlocked, and pre-cleaning updates the
  air-cleaning reading its button displays instead of synthesizing a climatization
  session (which surfaced a "Stop Climate" button that did not target pre-cleaning).
- Polestar metadata discovery no longer requests the removed VDMS `packages` field,
  which rejected the whole GraphQL query and triggered a 24-hour backoff.
- Chronos error-service authorization failures now enter capability backoff instead
  of being cached as empty results and retried every five minutes.
- Network tests now inject an in-memory API diagnostic store instead of clearing and
  writing fixture traffic to the user's persisted diagnostic archive.

## [1.3.4] - 2026-09-09

### Fixed

- CI documentation-link validation: the glossary's ADR-0012 target is committed, and
  the docs checker now catches files that exist locally but were never committed
  before they can break the CI job.
- The vehicle connection layer is more stable and makes fewer requests: one persistent
  stream per vehicle instead of separate connections per reading, reconnects happen
  only when the server closes the stream or the session actually expires, and
  background telemetry polls less often.

### Changed

- Vehicle history persistence deepened behind ChargingSessionLedger and
  VehicleHistoryLedger.
- Remote Command dispatch is unified: the Controls tab, `hisingen://` deep links, and
  Shortcuts intents cross one awaited dispatch authority with brand policy in the
  capability gate (ADR-0012). Deep-link remote commands now work on Polestar, and
  Shortcuts intents return the awaited provider outcome instead of polling.

### Added

- `make ci` mirrors every CI job locally (workflows, scripts, localization, docs
  links, build, tests, bundle and DMG validation), so a sync cannot fail on checks
  that only run on GitHub.
- Local Developer ID builds are notarized and stapled automatically when notarization
  credentials are configured, and `make notarize` staples an existing build.
- Releases cut themselves: after a green CI run on main the patch version bumps, a
  changelog entry is generated from commit history, and the release workflow is
  dispatched automatically. `[skip release]` in a commit message opts out.

## [1.3.3] - 2026-09-09

### Changed

- Charging updates arrive over one persistent stream per vehicle instead of separate
  connections per reading, and the stream runs only while the vehicle is charging or a
  remote command awaits confirmation. Climate activity keeps the normal polling cadence,
  because the available stream carries battery state and cannot make climate fresher.
- Streaming no longer reconnects on a two-minute cycle. Reconnects happen when the server
  closes the stream, the network changes, the selected vehicle changes, or the session
  actually expires, with increasing delays from 5 seconds to 5 minutes that respect
  server-provided retry windows.
- Repeated authorization, unsupported-service, or incompatible-schema failures pause that
  stream capability for hours instead of reconnecting indefinitely. An authentication
  failure reuses the shared single-flight token refresh once before any circuit opens.
- Routine telemetry polling pauses while the stream is healthy, falls back to the normal
  cadence while it reconnects, and the stream closes when charging ends or the vehicle
  reports itself unavailable.
- Background telemetry polls are less frequent: 120 seconds while charging or climate is
  active, 10 minutes while idle, and a 30-minute floor while the vehicle reports itself
  unavailable, reducing request volume against the provider.
- Command-confirmation streams close when their two-minute window lapses, even when the
  vehicle pushes no updates, so an expired confirmation cannot keep a connection open.
- Access tokens are reused until their real renewal window; starting a stream no longer
  acquires a token, and diagnostics exports report stream connection duration, disconnect
  reasons, reconnect attempts, message counts, token refreshes, fallback polls, and
  concurrent stream counts.
- Live-account testing gains a configurable stream soak (`HISINGEN_SOAK_SECONDS`) that
  verifies the single-stream, no-reconnect, and no-amplification invariants over
  sustained time against the real backend.

### Changed

- Remote commands from deep links and Shortcuts now go through the same single dispatch as the Controls tab, so all three surfaces answer identically about what a vehicle accepts. Deep links like `hisingen://lock` work on Polestar vehicles (they previously showed a "paired mobile devices only" notice while the Controls tab dispatched the same command), and Shortcuts return the vehicle's actual result immediately instead of waiting up to 60 seconds for a database poll.
- Lock/unlock/locate commands on Volvo now require the Approved permissions scope to be enabled everywhere; the Controls tab refuses with the same explanation Shortcuts always used, instead of letting the provider reject the command after the fact.

### Internal

- Charging history lives behind a single Charging Session ledger: the session state machine, sample integration, and its gap-tolerance policies now have one home, so the write-time summary and the read-time estimates (charging loss, tariff cost) can no longer disagree about what a "continuous charging period" means. Legacy summary reconciliation runs once per launch instead of re-scanning up to 1,000 rows on every vehicle refresh.
- All other local history reads (battery health, air quality, telemetry, trips, command audit, connectivity, cabin climate, fuel) go through one Vehicle History read interface; dashboard row caps and date-range filtering are decided in one place instead of per view.
- The app now uses exactly one SQLite database handle process-wide (previously up to three parallel connections to the same file from the app, Shortcuts intents, and image caching).
- Vehicle History CSV exports are unchanged in format; charging session, trip, telemetry, and air-quality exports now read through the ledgers above.

### Added

- A check-frequency choice in Settings → Updates. Automatic update checks now run hourly,
  every six hours, daily, weekly or monthly instead of the fixed daily cadence, and the
  choice is included in exported settings archives.

### Fixed

- Indirect TPMS vehicles (Polestar 2 and other warning-level-only cars) no longer present
  an unflagged reading as a verified all-clear. The tyre card, per-tyre dots, silhouette
  wheel rings and the Info diagnostics row stay neutral until the vehicle reports an issue
  or a real pressure measurement, and explain that the status comes from the vehicle's API
  and changes only when an issue is reported.


## [1.3.2] - 2026-09-09

### Added

- Polestar MyCars equipment details in Info and Factory Passport exports: charge-port
  location, drivetrain, engine, driver side, doors, infotainment, digital-key compatibility,
  NFC support, air-quality sensor coverage and advertised pre-cleaning runtime.
- Advertised daily charging targets appear as labeled presets in Controls, including
  targets that fall between the standard presets.
- Supported exterior-light warning coverage and a notice when MyCars software-version
  fields disagree, shown in Info.
- Per-reading timestamps in Info, plus observed warning, software, charging, lock and
  air-cleaning changes in Info and History. Activity is stored per vehicle and follows
  the existing history-retention and deletion settings.
- Departure and parking checks using fresh readings, with a charging estimate for a
  chosen departure time. Missing and stale readings remain unknown.
- Historical range estimates based on recorded electric consumption, current battery
  charge and configured usable capacity. Fuel readings and other vehicles are excluded.
- Observed air-cleaning intervals in History, excluding incomplete pairs and long gaps.
- Charging-state explanations distinguish disconnected cables, scheduled or paused
  charging, faults and active charging without confirmed power delivery.
- Estimated parked charge loss in observed history, collected while Hisingen runs with
  charging history enabled. Requires fresh battery/charging/odometer observations,
  unchanged reported mileage and no gaps over 20 minutes; the result is explicitly an estimate.
- Effective capability details identify explicit vehicle flags, recent service responses
  and model defaults. Diagnostic errors are grouped by service, code and action with
  duplicate records removed and record identities available for inspection.

### Fixed

- Session restoration reads the Polestar password only when authentication needs it,
  avoiding an unnecessary Keychain request during successful token refreshes.
- Keychain migration preserves the legacy credential when data-protection storage is
  unavailable. Denied reads and writes stop instead of retrying another Keychain,
  and missing-item reads are cached to avoid repeated lookups.
- Local app packaging prefers a valid Developer ID identity over development
  certificates and verifies the finished signature. Explicit unavailable identities
  fail instead of provisioning an unrelated development certificate.

- Polestar MyCars charging settings now read the schema-confirmed amperage bounds and
  minimum charge target. Empty settings messages no longer enable unsupported controls.
- Battery-capacity selection prefers valid GraphQL data, then the battery service, then
  MyCars, rejecting missing, non-finite and non-positive values.
- Corrected honk/flash capability values and validated explicit control-setting support.
  Climate requests omit seat and steering-wheel settings the vehicle does not support.
- Target and full-charge estimates remain separate, including Volvo energy responses.
  Accepted commands no longer replace sensor readings with requested values.
- The waiting-for-vehicle command receipt displays without requiring an optimistic
  sensor-value update. Command acceptance does not imply a confirmed vehicle outcome.
- Polestar tyre pressure uses verified wheel fields only; reference pressures cannot
  appear as wheel readings. Nested exterior-light warnings are decoded individually.
- Fleet totals use fresh readings, and incomplete charging coverage no longer appears
  as an idle fleet.
- Empty health-warning coverage remains unknown in readiness checks. Missing warning
  fields cannot create a warning-cleared history event.
- Climate controls use advertised temperature limits and independent front/rear seat
  support. Location current controls use vehicle bounds, and schedule validation rejects
  invalid times before dispatch while allowing overnight charging windows.
- Command receipts survive refreshes. Lock, window and pre-cleaning outcomes require
  a matching reading newer than the command; outcomes without confirmation remain labeled
  unconfirmed instead of becoming assumed successes.
- Notification posting checks the relevant sensor's freshness for charging, battery,
  health and opening alerts. Unknown cable states no longer produce disconnection alerts.
- Connectivity details distinguish old or undated readings from current reachability;
  missing signal strength is excluded from the history chart instead of appearing as zero.

## [1.3.1] - 2026-09-08

### Added

- Factory Passport export: the Info tab's Factory Build & Identity card can now export the
  vehicle's factory identity and specification (VIN, model, year, registration, internal ID,
  PNO34, build week, market, paint, upholstery, wheels, and one row per factory package) as a
  CSV. Fields the backend did not report export as empty cells rather than placeholders.
- Polestar raw wire-field capture: every battery-service field the app does not yet decode
  semantically is preserved raw (`PolestarRawWireField`) into `BatteryDiagnostics` and shown in
  the battery-diagnostics card, so previously invisible backend data is diagnosable instead of
  silently dropped.
- Polestar battery pack capacity from the wire: the C3 battery field 12 (observed 78.0 kWh) and
  the GraphQL `reportedBatteryCapacityKwh` now feed `VehicleState.reportedBatteryCapacityKwh`,
  anchoring battery-health and charge-energy estimates to the backend's own figure.
- Polestar OTA release notes and build metadata: `CarSoftwareInfo` description short/long
  fields, `qb_code`, and the schedule originator are decoded and surfaced (long descriptions
  stripped of HTML) in the vehicle and Info software cards.
- Polestar OTA schedule countdown: SchedulerService `relative_time` (minutes until install)
  surfaces as an "Installs In" row; the backend's idle sentinel (−2) is never shown as a
  countdown.
- Polestar GetMyCars ownership and sunroof capabilities: `userIsLinked`, `userIsOwner`, the
  backend registration plate, and the Locks sunroof-remote-control flag are decoded (tri-state;
  absent flags never read as "unsupported") and shown in the capability inspector.
- Polestar Chronos error record identity: GetErrors outer record id and VIN are retained for
  support-bundle traceability, and the sub-error `Action` enum gets a human-readable label.
- Cabin thermal overview: a 2D matrix in the Interior & Cabin card showing driver/passenger
  seat and steering-wheel heating levels with the cabin-to-target temperature, including an
  accessibility summary.
- One-tap cabin pre-clean from the CleanZone air-quality card, routed through the standard
  remote-command authorization pipeline and gated on the backend-reported purifier state.
- Polestar owner gate: when GetMyCars explicitly reports `userIsOwner == false`, remote commands
  are refused with a distinct explanation. An absent flag (unknown ownership, Volvo, or older
  snapshots) never blocks a command.
- Polestar token diagnostics: `token_type` and `id_token` from the IdP response are decoded
  in-memory (never persisted or logged) so a grant-type change would be visible.
- Polestar availability reason 7 now renders as "Transport error", and any future unmapped
  availability reason renders as "Unknown reason (n)" instead of disappearing.
- Polestar VDMS discovery now requests factory packages (`packages { name }`), completing the
  exterior/interior/wheels metadata set.
- Polestar odometer average speeds (manual and automatic trip periods, km/h) from the
  schema-verified Odometer fields 5/6, shown per trip meter with unit conversion, plus a
  retained reading timestamp for odometer, health, and exterior responses.
- Polestar independent tailgate-lock status from the schema-verified Exterior field 16,
  displayed separately from the central lock and never inferred from the tailgate open state.
- Polestar engine-hours-to-service from the schema-verified Health field 2, with the
  health reading timestamp retained.
- Polestar MyCars model, model-year, and delivery-market fallbacks, with VIN-matched
  decoding and request ID/VIN fields in the request body.
- Polestar digital-twin alarm status, including explicit idle, triggered, and unknown states.

### Changed

- Centralized fleet membership and retained snapshots in `FleetStore`, session restoration
  in `SessionManager`, and credential-change handling in `VehicleSessionController`.
  Vehicle fetches prepare their own VIN-specific metadata.
- Polestar capability caches now follow the underlying reading across feature aliases.
  Exterior status, trip meters, connectivity, and charging-current limits refresh after
  30 seconds; climate status after 15 seconds; schedules after 60 seconds.
- Unsupported Polestar RPCs are remembered per backend and VIN for 24 hours. Old unscoped
  records are discarded, and unavailable status remains visible during capability backoff.

### Fixed

- Polestar exterior-light failure labels now match the upstream Health schema. The previous
  mapping named the wrong lamps (field 14 reported as "left low beam" instead of "left brake
  light") and labelled a field 29 that does not exist upstream.
- Superseded Polestar sign-in and refresh responses can no longer overwrite a newer
  session. Background restoration cannot replace an active interactive web login.
- Command authorization verifies that command and telemetry tokens identify the same
  account. Command-token storage failures reach callers, with rotated tokens retained
  in memory for recovery.
- Sign-out clears local credentials and displayed account state before remote revocation.
  A delayed revocation cannot clear a subsequent login.
- Replacing a Polestar browser sign-in closes the previous window and rejects stale
  callbacks. Website landings without the app's OAuth callback retry the original request
  once with the same login cookies, addressing the reported handoff in issue #19; live
  confirmation of that browser-specific failure remains outstanding.
- A saved Polestar password alone no longer marks the Settings account as connected.
- Optional Polestar reads reject results from superseded sessions, and cancellation no
  longer creates capability backoff. Location/weather fallbacks stop on authentication,
  rate limiting, cancellation, and transport failures; HTTP 429 retains `Retry-After`.
- MyCars installed software now reaches the software views even when OTA discovery is
  unavailable, and remains distinct from a pending update's target version.
- “No update available” is shown only after successful empty OTA and scheduler responses;
  failed requests retain unknown status.
- Keychain reads no longer return a newly written value from memory when its durable
  write failed.

## [1.3.0] - 2026-08-30

### Added

- Settings → Account has a one-click **Re-sign In** for each connected brand that renews the
  session without re-entering anything: Polestar through its interactive browser window (no
  Polestar ID password), Volvo by re-running the browser OAuth with the developer keys
  already saved. When a brand's session has expired but its credentials are still on file the
  card now says "Session Expired" and shows the Re-sign In button prominently, instead of
  reverting to the full "Not Connected" credential form.
- Spot-price charging recommendation on the Controls tab: fetches Swedish day-ahead
  electricity prices (elprisetjustnu.se, areas SE1–SE4), finds the cheapest contiguous
  window long enough to reach the charge target from the current state of charge, and
  shows that window with its estimated energy cost. Advisory only, it never changes the
  vehicle's own charging schedule, and prices are fetched once per area, then the window
  is re-solved locally as state of charge changes rather than re-fetched.
- Calendar preconditioning: Hisingen can start cabin climate a configurable lead time
  before timed events in calendars you choose (Settings → Features). It runs as a
  menu-bar scheduler that arms a single timer for the next event and re-checks on wake
  and on calendar changes, targets the active vehicle, and, being a preconfigured
  automation with nobody present to answer a prompt, dispatches the routine climate
  command without the interactive device-owner confirmation. Requires calendar access.
- Trip purpose tagging and a Monthly Mileage Report: mark detected trips **Business** or
  **Private** on the History tab and get a per-month business/private distance split with
  CSV export. Purposes are stored locally, per vehicle.
- Live API Diagnostics inspector (Settings → data & storage): a filterable,
  auto-refreshing view over the already-redacted API request/response ring buffer, which
  was previously export-only.
- Charge-target and current-limit sliders now use the minimum/maximum the vehicle
  advertises through its `GetMyCars` capabilities (both the older boolean and the newer
  settings-message wire shapes are accepted), falling back to the conservative
  40–100 % / 6–32 A ranges when the vehicle does not report them.

### Changed

- Minimum supported macOS is now **15 Sequoia** (was 14 Sonoma).
- The project builds in the **Swift 6 language mode** with complete concurrency
  checking declared in `Package.swift` (`swift-tools-version:6.0`); Xcode 16 or a
  Swift 6.0+ toolchain is now required to build from source. The strict-concurrency
  compiler flags previously passed only in CI are now enforced on every build.
- CI runs the build-and-test matrix on `macos-15` (the deployment target) instead
  of a `macos-14` + `macos-15` pair.
- Replaced the remaining `DispatchQueue.main.asyncAfter` timers in view and
  notification code with structured-concurrency `Task.sleep`.
- Broke the ~1,100-line `AppDelegate` "god object" apart into a composition root
  plus focused units, each talking to the shell through a narrow context
  protocol and with behaviour unchanged: `VehicleSessionController` (brand
  switching, stored-session resume, and the `RefreshCoordinator` lifecycle and
  callback wiring), `SignInCoordinator` (the three interactive OAuth flows and
  their callback routing), `URLCommandRouter` (`hisingen://` deep links plus the
  `GetURL` Apple Event), `GarageScanner` (the background fleet-refresh loop),
  `UpdateController`, `LaunchAtLoginController`, `MainMenuController`,
  `ConnectionTester`, `DockWarningBadge`, `RemoteResultPresenter`, and a
  `HistoryRetention` prune helper; the slow-charging anomaly check and the
  notification-authorization gate moved into `Notifier`. `AppDelegate` is now
  ~460 lines and does little beyond wiring its collaborators together.
- Finished migrating the test suite off XCTest assertions to Swift Testing
  (`#expect` / `#require`).
- Broke `SettingsView` (≈3,000 lines) into a composition root plus per-card views,
  `SettingsNotificationsCard`, `SettingsCapabilityMatrixCard`, `SettingsUpdatesCard`,
  `SettingsFleetCard`, `SettingsRemoteControlsCard`, `SettingsVehicleDataCard`,
  `SettingsChargingStatOrderCard`, and a shared `SettingsFeatureToggleRow`, each binding
  straight through `PreferencesStore` via a shared `PreferenceBinder` instead of a local
  `@State` mirror seeded in `.onAppear` and written back in `.onChange`.
- Reorganised `Sources/Hisingen/UI/` into feature folders (`Shell/`, `Vehicle/`,
  `Controls/`, `Info/`, `History/`, `Settings/`) alongside the existing `Components/` and
  `Theme/`.

### Fixed

- Hardened API diagnostics after an exhaustive support-bundle audit:
  - OAuth/token response bodies are now metadata-only, every JSON key ending in `_token`
    is redacted, and long OAuth transaction identifiers are removed from endpoint paths.
  - Each retained request carries app/build/process/launch provenance, an explicit payload
    omission reason, and a semantic outcome so GraphQL/property failures inside HTTP 200
    responses appear as errors in the live inspector.
  - The diagnostic export schema is now version 2 and garage scans report per-brand success,
    failure, and partial-pass state instead of presenting a failed dormant account as a
    healthy zero-vehicle scan.
- Coalesced simultaneous Polestar OIDC discovery and saved-charge-location requests, persisted
  negative gRPC service capabilities and VDMS backoff across relaunches, and stopped the empty
  odometer response from falling through to the unsupported Dashboard service.
- Added category-specific Volvo telemetry caching for slow-changing diagnostics, tyres,
  warnings, odometer, statistics, command lists, fuel, and location; preserved permission and
  market backoffs through session resets; and now distinguish a location market restriction
  from a missing permission on other endpoints.
- A second Hisingen process now activates the existing menu-bar instance and exits before it
  can race rotating refresh tokens, Keychain writes, or the persistent diagnostic ring.
- Remote controls now require a provider-backed state fetched within the last ten minutes,
  preventing commands from becoming active against a stale startup snapshot.
- Cut redundant background network traffic found in a diagnostic bundle:
  - The five-minute garage scan no longer re-restores a dormant brand's session every
    pass. It only re-establishes a session that has actually gone cold; a warm one already
    has everything `fetchVehicleState` needs, and its access token is renewed lazily. This
    removes a forced token grant and a full vehicle re-discovery per pass per dormant brand.
  - The Volvo token refresh is properly single-flighted: a grant that landed seconds ago is
    reused instead of every request in the ~20-endpoint telemetry fan-out (and every request
    that `401`s at once) starting its own, and the renewal threshold now scales to a
    short-lived token instead of treating it as perpetually stale.
  - Polestar reads now map gRPC status codes the way the command path already did: `12`
    UNIMPLEMENTED, `14` UNAVAILABLE, `16` UNAUTHENTICATED, instead of collapsing everything
    into "unexpected response". An unimplemented service (e.g. `GetLatestDashboard` on
    Polestar) is remembered and skipped for the rest of the session and backed off for
    hours, rather than re-called and re-failed every refresh; a `16` on a read now triggers
    re-authentication.
  - The app-backend "VDMS" discovery source (colour, upholstery, wheels, package names)
    started answering `426 Upgrade Required`: the spoofed `X-Polestar-Force-Update-Version`
    was `6.2.0`, which is below the backend's current floor and does not match any real
    Polestar app build (the Android app is on 5.x). It now sends `5.11.0` /
    `PolestarApp/5.11.0b1111 Android/14`, a value cross-checked against
    `kildahldev/unofficial-polestar-api`, which hit the identical 426 and fixed it with the
    same bump.
  - Past the 426, VDMS then rejected the token with "Could not validate the accessToken":
    the app-backend validates against the *command* client (`lp8dyrd_10`), not the web
    session token. VDMS discovery now uses the command-client token when remote commands are
    authorized, and is skipped entirely otherwise (rather than firing a request that is
    guaranteed to fail). A 426, an API-shape mismatch, or a token the app-backend refuses to
    validate now backs VDMS off for a day instead of being re-attempted on every discovery.
  - A Volvo refresh token the identity provider has declared dead (`invalid_grant` /
    `expired_token`) is now cleared from memory and the Keychain the moment it is rejected,
    so `hasResumableSession` flips to false and the resume / five-minute garage-scan loop
    stops replaying it; every replay was a failed login counting toward Volvo's per-client
    lockout. A bare 401, `invalid_client`, or a network error still leaves the credential
    untouched.
  - Stale `*.pre-vN.bak` database snapshots (a full-size `VACUUM INTO` copy written before
    each schema migration and never deleted, which left several ~20 MB files beside the live database
    after a few version bumps) are now pruned once the schema has fully reached the latest
    version.
  - Polestar location is fetched once per refresh: the weather lookup reused the location
    the telemetry sweep already fetched instead of issuing its own.
  - The Polestar OIDC well-known document is cached for six hours instead of re-fetched on
    every session restore / brand switch.
  - Volvo endpoint back-offs (e.g. a region-restricted `location` endpoint returning `403`)
    now persist across launches, so a known-unavailable endpoint is not re-probed once per
    launch forever.
  - Spotlight indexing stops retrying for the session once the system reports it is
    unavailable (`CSIndexErrorDomain` -1000), and cancelled requests (`URLError.cancelled`
    / -999, normal during teardown) are no longer written to the API diagnostic log as errors.
- The render-image cache (`vehicle_images`) is now pruned by the weekly retention job,
  dropping entries older than 120 days and capping at 24 rows, instead of growing unbounded;
  a full-resolution PNG plus thumbnail per (vin, angle) was the largest contributor to a
  multi-megabyte database.
- Diagnostic bundles now include a `garageScan` section (passes, last-pass duration,
  vehicles scanned). `refreshDiagnostics.refreshAttempts` only ever counted the active-brand
  refresh loop, so a bundle could show "7 refreshes" while the garage scan had quietly made
  hundreds of requests against the dormant brand.
- Polestar remote-command authorization is now surfaced and diagnosed properly. Settings →
  Remote Controls shows whether the command client is authorized and marks the exact
  toggles that need it (locks, climate, windows, cabin cleaning, locate); charging,
  timers and software installation, which work with the account sign-in alone, are no
  longer implied to need it. A failed command-token refresh now tells "not authorized,
  re-authorize in Settings" apart from "couldn't reach Polestar, try again", and a
  rejected refresh token is cleared instead of re-tried on every command. The
  authorization is refused if it comes back without a durable refresh token (it would
  otherwise expire silently after an hour), an abandoned browser flow can no longer be
  completed after 10 minutes, and the command-client token is threaded through each
  dispatch as a parameter instead of shared actor state that a concurrent command for
  another vehicle could overwrite mid-flight.
- `VehicleDatabase` no longer shares one `JSONEncoder` / `JSONDecoder` /
  `ISO8601DateFormatter` across operations: `saveSnapshot` encoded outside the SQLite
  lock and the backup path reconfigured a shared encoder, so a concurrent write raced an
  unsynchronised instance and could change the on-disk snapshot format. Each operation
  now uses its own.
- The v1 schema migration's `PRAGMA user_version` bump is now gated on the target columns
  existing and grouped with its data-migration statement, so a transient failure can no
  longer advance the schema version past the legacy-row quarantine (matching the v2
  block's guard).
- Volvo Connected Vehicle API v2 alignment, from a full endpoint-by-endpoint audit: every
  endpoint response shape below was verified against a live production vehicle:
  - Remote-command results now map every documented `invokeStatus` to a specific message.
    `VEHICLE_IN_SLEEP` reads as "try again in a few minutes" rather than a hard failure,
    privacy mode and wrong-usage-mode rejections say exactly that, and `UNKNOWN` is treated
    as "not confirmed yet" instead of a rejection.
  - Command POSTs are locally throttled to Volvo's 10-requests-per-minute command quota, so
    a rapid lock→unlock waits a few seconds instead of drawing an HTTP 429.
  - Command capability probing now reads each command's real invocation path from its `href`
    (the list labels honk+flash `HONK_AND_FLASH` while its endpoint is `honk-flash`), so the
    probe and the dispatch agree.
  - `descriptions.upholstery` (and other descriptor strings) arriving as the literal string
    `"null"` are now treated as absent instead of rendering "null" in the UI.
  - `chargerPowerStatus: "NO_POWER_AVAILABLE"` from `/energy/v2/state` now maps to "No power"
    instead of "Unknown"; a zero `estimatedChargingTimeToTarget` while parked no longer shows
    a "Time to Target: 0m" row.
  - The automatic-trip average consumption from `/statistics` (`averageEnergyConsumptionAutomatic`)
    is now shown as "Avg (Automatic Trip)" in Battery Diagnostics; it was fetched but never
    surfaced; the fuel equivalent (`averageFuelConsumptionAutomatic`) is decoded and used as a
    fallback.
  - `externalColours` (array form) is accepted in vehicle details alongside the flat
    `externalColour` string.
  - A tyre TPMS hardware fault (`NO_SENSOR` / `SYSTEM_FAULT`) is now a distinct "Sensor
    fault" state instead of being indistinguishable from "no data".
  - A `404` from an optional telemetry endpoint now backs off for an hour and persists,
    instead of being re-probed every few minutes. Confirmed there is no `/environment`,
    `/climatization-status` or software/OTA resource in v2 (all 404), and that Energy API v1
    and the Extended Vehicle API are gone (HTTP 410); Hisingen already used their v2
    replacements.
  - Removed the decoded-but-unused `commandId` (v2 commands are synchronous) and the
    per-field `code` / `message` slots.

## [1.2.5] - 2026-08-29

### Added

- Info tab cards for parking-location weather, OTA/software-update status
  (installed and available versions, update state, scheduled install, estimated
  duration, and failed-update warnings), Chronos vehicle errors, battery
  diagnostics, saved charge locations, and cabin-climate readings.
- Static model-family charge-port reference (connector standard, peak AC and DC
  power) on Powertrain & Specs, and a capability inspector for Volvo vehicles
  derived from the model capability profile rather than the Polestar-only
  GetMyCars flags.
- Info tab header showing data freshness / offline status, with a manual Refresh
  action, a jump-to-section menu, and Copy / Export of a plain-text vehicle
  report.
- Odometer-trend chart and a link into the History tab from the Info activity
  card, plus open-in-Preview, copy, and save actions on the hero render.
- History tab: a charging-sessions list that opens a session's curve on tap, a
  Charging by Location breakdown, a Charging by Month energy-and-cost chart, a
  Driving Patterns card (departures by hour, weekday vs weekend distance per
  day), an indicative Emissions vs Petrol estimate and, for combustion and
  hybrid vehicles, a fuel-consumption trend plus a tank-to-tank Fuel Economy
  card with a price-per-litre trend.
- Detected-trip rows expand to show start and end points with individual map
  pins and a start-to-end route link, and can be hidden per vehicle when
  odometer segmentation combined or invented them.
- 90-day and 1-year history periods and a year-to-date comparison row.
- Scrub-to-inspect on the distance, consumption, odometer, and battery-health
  charts, VoiceOver data descriptors for those charts, and legends on the
  consumption and particulate charts.
- Charging-curve additions: a day/night tariff energy split, a derated-charger
  warning when a session's peak is far below the usual for that location, a PM10
  particulate series, a cabin-filter replacement estimate, and an optional
  overlay of the previous session's curve.
- History exports for the automation log, fuel fill-ups, and cabin climate; an
  option to export the selected period instead of full history; and Copy Summary
  and Print / Save as PDF actions.
- Trip search and sort (newest, distance, duration), fuel fill-up pagination
  with running spend and volume totals, and a manual Refresh action on the
  History tab.
- Controls tab: schedule a downloaded OTA update for later (in 2 / 8 / 12 hours),
  add the vehicle's current position as a saved charge location, rename a saved
  location, and set a location's minimum charge level; rear-seat heating controls
  behind a disclosure in the climate card; a "Schedule departure preconditioning"
  shortcut; and a "Re-check what this vehicle supports" action shown under dimmed
  or unprobed cards.
- Controls tab charge-target presets extended to 50 / 60 / 70 / 80 / 90 / 100%
  and the slider floor lowered to 50%.
- Settings now has searchable section navigation for Accounts, Appearance,
  General, Features, Notifications, Privacy & Data, Updates, and About, plus a
  privacy dashboard and persistent garage ordering.
- Settings transfer can export, import, and reset an allowlisted preference
  archive without credentials, sessions, VINs, nicknames, history, precise
  location policy, device-owner authentication policy, or remote-command grants.
- Data management adds selectable 30 / 90 / 180 / 365-day sample retention,
  complete local-history JSON export, database statistics, and separately
  confirmed actions for pruning, clearing location history, and erasing local
  vehicle data.
- Feature controls expose the previously hidden vehicle switcher, app-update,
  vehicle-error, and real-time-update flags; capability results can be filtered
  and exported; and notification timing and battery thresholds are configurable.

### Changed

- The Info tab loads all of its local-history data (air quality, connectivity,
  charging sessions, the battery-health log, and telemetry) on a single
  background task instead of querying SQLite from inside the view body, and the
  parking-address lookup no longer re-runs on every redraw.
- Reordered Info cards so doors, tyres, fluids, errors, and software appear above
  cosmetic detail; unreported capability rows are collapsed behind a disclosure.
- The selected studio-render angle is now persisted, and the remaining
  hard-coded Info strings (compass headings, air-quality units, altitude) are
  localized.
- Card headers, charts, progress bars, and the hero image on the Info tab expose
  VoiceOver labels, values, and heading traits.
- The History tab splits its load into period-scoped and lifetime queries, so
  changing the range no longer re-runs the battery-health, odometer, and fuel
  history, and a loading skeleton shows on first open.
- The selected charging session is remembered per vehicle, the curve opens on
  demand instead of auto-selecting the newest session, and new telemetry
  refreshes the open History tab instead of leaving it stale.
- History numbers use the platform's decimal and grouping separators, chart
  series use the theme palette, chart heights track the system text size, and
  the three repeated "period selector doesn't apply here" captions were replaced
  by one note under the period picker.
- The month-over-month comparison measures the elapsed part of this month
  against the same number of days a month earlier instead of a partial month
  against a whole one, and its deltas are coloured good/bad only where a
  direction is meaningful.
- The automation & commands card reports command latency, a per-command
  breakdown, and recent failure reasons.
- Controls tab shows each remote-command outcome inline (successes clear
  themselves, failures stay until dismissed) so a result is visible even with
  system notifications off, marks the specific control that is mid-send with a
  "Sending…" badge, ticks a haptic on every dispatch, and warns when the vehicle
  is reported offline.
- Dimmed Controls cards now state why they are inert (feature off, unsupported,
  or provider-unimplemented) instead of only fading, and the "climate/charging/
  locks…" banner lists the features actually enabled rather than fixed copy.
- "Max Heat" no longer overwrites the saved steering-wheel setting as a side
  effect; the temperature steppers move in whole display units so a Fahrenheit
  setpoint never shows the same value twice; per-location charge sliders commit
  once on release instead of firing on every drag tick; the remote-engine-start
  runtime is remembered; charge-target, current, and location numbers use the
  platform's digits and units.
- Controls preset chips, steppers, sliders, and schedule-editor weekday buttons
  expose VoiceOver labels, values, and selected traits; the spinning-fan
  indicator holds still under Reduce Motion; and the schedule editor blocks a
  zero-length charging window and grows with the system text size.
- Settings feature opt-outs are authoritative across launches, bulk enablement
  excludes remote controls, remote controls require a separate confirmation,
  and unsupported controls are gated by the active vehicle capability profile.
- Database maintenance is awaited off the main thread, refreshes statistics on
  completion, and reports real SQLite or file-write failures instead of showing
  optimistic success. Settings import and reset now notify every affected app
  subsystem before the panel closes.
- Account, tariff, currency, VIN, battery-capacity, and reference-range inputs
  are validated before persistence; plaintext credential drafts are cleared
  after handoff and when the account form disappears; reusable controls expose
  additional VoiceOver labels and hints.
- Localization validation now requires exact key parity and unique keys across
  all 15 shipped locales.
- Signing out (and switching accounts) now keeps local charging, trip, and health
  history by default. A new Settings → Privacy & Data toggle, "Erase local history
  on sign out" (off by default), restores the previous wipe-on-sign-out behaviour;
  the separately confirmed "Erase local vehicle data" action still removes it
  outright.
- The app bundle identifier is now `io.kheirallah.hisingen` (was a
  UUID-suffixed variant). A one-time launch migration copies existing
  preferences forward from the old identifier so no settings are lost.

### Fixed

- Signing out no longer erased months of local vehicle history as a side effect of
  a re-signed local build, a dismissed Keychain prompt, or an accidental sign-out.
- The vehicle database no longer falls back to a temporary directory macOS purges
  when Application Support is briefly unavailable; it degrades to a logged
  read-only state instead.
- A database that fails `PRAGMA quick_check` on launch is now quarantined to
  `hisingen.sqlite3.corrupt-<timestamp>` and recreated, instead of the schema
  layer silently rebuilding an empty database over a corrupt file. A one-shot
  `hisingen.sqlite3.pre-v<n>.bak` copy is written before any schema migration.
- File-write failures from the Info tab's CSV, vehicle-report, and image exports
  are now surfaced in an alert instead of failing silently.
- The History period selector's custom range now respects its end date, "All"
  and custom ranges no longer cap silently at 1 000 rows, the empty state no
  longer renders beneath populated cards, and it distinguishes "nothing in this
  range" from "nothing recorded yet".
- Deleting a fuel fill-up asks for confirmation, and History CSV export failures
  are surfaced in an alert instead of failing silently.
- The odometer and battery-health charts use monotone interpolation so the line
  cannot visually dip below a real reading.
- Corrected the Appearance-card hierarchy, made panel presets persistently
  disable custom geometry, removed a fake fixed-duration Volvo sign-in spinner,
  and wired “Check Now” to the signed stable update service.
- Prevented settings archives from exporting VIN-bearing garage order or remote
  feature grants, and made oversized or non-allowlisted archives fail closed.
- Location clearing and local-data erasure now wait for SQLite compaction, clear
  legacy UserDefaults caches, remove per-vehicle fuel and cached-image rows, and
  include every durable history table in the JSON history export.

## [1.2.4] - 2026-08-28

### Added

- A durable charging-session lifecycle engine with explicit active, paused,
  pending-completion, completed, interrupted, and abandoned states; versioned
  summaries now retain their calculation source, confidence, sample coverage,
  capacity reference, completion reason, target, and tariff snapshot.
- Charge-history exports and privacy backups now include summary provenance and
  the saved day/night tariff inputs used for each session.
- Five-at-a-time pagination for detected trips, with newer/older navigation that
  retains the active history-period filter.
- Read-only, credential-gated live Polestar integration coverage for sign-in,
  vehicle discovery, state refresh, session restoration, and sign-out.
- Regression coverage for legacy cached vehicle snapshots, including migration
  to SQLite and redaction of location, owner, and registration data.
- Native macOS updates powered by Sparkle: signed background checks, standard
  in-app download/install/relaunch UI, a “Check for Updates…” menu command,
  update-available status actions, and preferences for automatic checking and
  downloading.

### Fixed

- Kept scheduled pauses and one-poll disconnects inside the same physical charge,
  finalized faults immediately, and quarantined stale or zero-gain observations
  instead of exposing phantom `0 kWh` sessions.
- Prevented sparse power samples from underpricing SoC-derived sessions by using
  their timing only to weight the saved day/night tariff across the authoritative
  session energy total.
- Reconciled charging-session summaries with their observed SoC samples, recovered
  energy and cost estimates from legacy zero-value records when possible, excluded
  unfinished/empty observations from history, and prevented stale stop snapshots
  from erasing a real charge.
- Corrected Sparkle framework packaging so clean builds discover the built
  framework reliably and installed apps resolve it from `Contents/Frameworks`.
- Made appcast publication fail closed when release notes are missing, the
  Ed25519 public key is malformed, the private key does not match it, or feed,
  archive, and release-note signatures are incomplete.
- Stopped manual update checks from remaining stuck in the checking state when
  Sparkle aborts, without overwriting later download or installation states.
- Prevented Swift CodeQL runs from timing out during analysis and moved the
  pull-request-only dependency review into a dedicated workflow, eliminating
  permanently skipped jobs from push and scheduled security runs.
- Revalidated the active vehicle, provider, and VIN after remote-command
  authorization, preventing a command approved for one vehicle from being
  sent after the active context changes.
- Sanitized and migrated legacy `UserDefaults` vehicle snapshots before reuse,
  so historical sensitive data is not retained in the old cache.
- Moved shutdown diagnostic flushing off the main actor to avoid a termination
  deadlock.
- Honored injected preference stores consistently for floating charging-panel
  and privacy-redaction settings.
- Deferred website Three.js scene initialization until its corresponding view
  nears the viewport, reducing unnecessary startup parsing and GPU work.

### Changed

- Charging energy now uses integrated observed power when at least 70% of the
  session is covered, otherwise falling back to SoC change × usable capacity;
  the UI explains the chosen source and confidence rather than implying every
  value came from SoC.
- Historical costs use the tariff and currency saved when each session began,
  and the dashboard refuses to silently add costs recorded in mixed currencies.
- Charging curves now render rounded SoC as steps, break and shade unobserved
  intervals longer than 15 minutes, avoid inventing power values for missing
  samples, and show energy source, confidence, coverage, and gap count.
- Separated durable history record contracts from `VehicleDatabase`, keeping
  schema/repository behavior and its public data types in focused files.
- Hardened the release pipeline to sign and notarize builds, generate a
  signed Ed25519 appcast with Sparkle, and publish the update feed, artifacts,
  and release notes automatically.

## [1.2.3] - 2026-08-24

### Added

- Interactive in-app `WKWebView` authentication fallback for Polestar when the
  default headless sign-in flow is rejected with intermediate identity provider
  challenges (such as 2FA/MFA, CAPTCHA, Terms of Service updates, or password
  resets), allowing users to complete verification without leaving Hisingen.
- "Interactive Verification Required" prompt and action button in Settings
  Account credentials form when Polestar requires interactive authorization.
- Unit tests covering Polestar web authorization URL construction, PKCE parameter
  formatting, and state validation.

### Fixed

- Removed default macOS blue keyboard focus border/highlight around expandable
  disclosure buttons (such as "Charging Details", "Charging History",
  "Calculation Signals") across all tabs and panels.
- Fixed SQLite database schema migration queries to inspect existing table
  columns via `PRAGMA table_info` before executing `ALTER TABLE`, and properly
  set `PRAGMA user_version = 1;`, preventing non-fatal `duplicate column name`
  exceptions from being logged on launch.
- Upgraded client app version headers in Polestar secondary GraphQL vehicle
  discovery to prevent HTTP 426 (Upgrade Required) responses, and lowered
  fallback logging to informational when primary discovery succeeds.
- Added system indexing availability checks to macOS CoreSpotlight integration
  and gracefully handled error code `-1000` (indexing unsupported/disabled)
  without flooding diagnostic logs.
- Extended backoff duration from 5 minutes to 1 hour for region-restricted or
  permission-denied optional Volvo endpoints (such as `/location` when
  forbidden), avoiding repetitive failing API cycles and lowering log severity
  to informational.
- Improved Settings Account connection status indicator to dynamically reflect
  warning orange when a live connection test fails, providing clear visual
  feedback between stored local credentials and live server reachability.

## [1.2.2] - 2026-08-23

### Added

- Selectable panel sizes for the menu bar dropdown (Settings → General →
  Panel Size): Compact, Standard, Large (tall), Wide, and Grand (wide & tall)
  presets control both the width and height of the popover. The choice is
  persisted, applied live while the panel is open (switching a preset
  resizes the dropdown instantly), and every view (dashboard, settings,
  sign-in) follows the selected width automatically.
- Content Density control beside Panel Size: zooms everything inside the
  dropdown independently of the window preset (Compact 85%, Standard 100%,
  Relaxed 115%). Because the content tree is laid out at the inverse scale
  and then scaled into place, a Grand panel at Compact density shows
  substantially more rows before scrolling instead of just stretching the
  same content larger.
- Custom Size overrides with independent width and height sliders (bounded,
  snapped to 10/20 pt steps), a Reset Sizes button, a proportional size
  preview against the Standard panel, and VoiceOver labels plus selected
  traits on every preset tile. All panel/density strings are localized in
  all sixteen languages.
- Quick switching without opening Settings: the status icon's right-click
  menu gained Panel Size and Content Density submenus with checkmarks on the
  active options; picking a preset there also clears any custom override.
- Responsive Wide/Grand layouts: mid-size vehicle cards flow two per row
  above a 500 pt width instead of stretching full-width one by one, and the
  hero car render grows up to +35 % with the extra width, including its
  decode budget, so larger renders stay sharp rather than upscaled.
- Card Layout setting (Settings → General) decides how those mid-size cards
  (tires/TPMS, vehicle location, fuel & engine, doors & openings) flow on
  wide panels: Full Width (default, every card spans the panel) or Two
  Columns (side by side). Applies live and is localized in all languages.
- Panel auto-close setting (Settings → General → Panel auto-close) chooses
  how the dropdown behaves when focus moves elsewhere: Keep Open Until
  Dismissed (the previous behavior: the panel stays until the menu bar icon
  is clicked again) or Close When Switching Apps (standard macOS popover
  behavior: any click outside, including another app taking focus, closes
  it). The choice applies live to an open panel, persists across launches,
  and defaults to Keep Open so upgrades change nothing; a click guard keeps
  the icon toggle from instantly reopening a panel macOS just auto-closed.
- Two new PanelCloseBehavior unit tests covering the default mapping and the
  transient/semitransient popover-behavior translation.
- Twelve new PanelLayout unit tests covering persistence round trips,
  fallbacks for corrupt values, custom-override clamping, the
  logical-times-scale = physical-width invariant, whole-point rounding, the
  screen-fit clamp with injected visible-frame heights, and the Card Layout
  default/round-trip.

- Full Fleet Multi-Car & Cross-Brand Switching:
  - 1-click switching to any vehicle in your fleet from the top header dropdown
    menu, hotkeys (⌃⌥1..9), and status bar context menu, supporting multiple
    Polestars, multiple Volvos, and mixed fleets.
  - Enriched Garage & Fleet manager in Settings (Settings → Garage & Fleet):
    - **Fleet Summary Banner**: aggregate overview of total combined fleet driving
      range, live charging count with aggregated charging power (kW), and combined
      fleet odometer mileage.
    - **Vehicle Render Thumbnails**: dynamic 3D exterior render thumbnails from
      cached vehicle studio assets for each vehicle.
    - **Per-Vehicle Theme Linking**: assign individual app themes per vehicle
      (e.g., Swedish Gold for Polestar, Volvo Iron for Volvo); switching active cars
      automatically updates the app's visual accent theme.
    - **Rich Telemetry Status**: displays live battery/fuel percentage, charging
      status and wattage, driving range, lock state, and relative data freshness.
    - **Custom Nicknames & 1-Click Switching**: inline nickname editing and
      instant active vehicle switching.
  - Multi-account connection status in Settings (Settings → Account):
    displays true background connection states for both Polestar and Volvo
    (Connected · Active Account vs Connected · Inactive Account), with a
    1-click "Set Active" button to fast-switch accounts without re-entering
    credentials.
  - Fleet-wide menu bar tooltip: hovering over the status bar icon displays
    live multi-line readouts for every vehicle in your fleet (e.g.
    `● Polestar 2: 78% · 310 km · Locked` and `○ Volvo EX30: 94% ⚡ · 412 km · Locked`).
  - Multi-vehicle support in macOS Shortcuts & App Intents: Get Vehicle Battery,
    Get Vehicle Status, Get Charging Status, Get Recent Trips, Where Is My Car,
    Lock Vehicle, Unlock Vehicle, Start Cabin Climate, Stop Cabin Climate,
    Flash Vehicle Lights, Honk and Flash Vehicle, and Set Charge Target all
    accept an optional `vehicle` parameter (matching by vehicle nickname or
    full/partial VIN).
  - New `Get Garage Status` (`GetGarageStatusIntent`) macOS Shortcut intent
    returning a combined battery, range, charging, and lock summary for all
    vehicles across your fleet.
  - Deep-link URL vehicle routing (`hisingen://select-car?vin=...` and
    `hisingen://select-car?index=...`); command routes (`hisingen://lock?vin=...`,
    `hisingen://climate/start?vin=...`) automatically switch to and target the
    designated vehicle before executing.
  - Instant fleet discovery: preloads all cached snapshots across all accounts
    on app launch and runs an immediate fleet sync upon completing account
    sign-in.
  - Comprehensive unit test suite (`MultiCarFleetSwitchingTests.swift`)
    covering brand-aware token resolution, non-destructive session
    restoration, fleet VIN aggregation, and AppIntents multi-vehicle resolution.

- Regression coverage for same-account multi-vehicle selection, reproducing
  the original two-car switch lockup across vehicle chips, the switcher menu,
  keyboard cycling, and context-menu paths.

- Diagnostic log export (Settings → SQLite Storage & Data → Export Diagnostic
  Logs): bundles app/system metadata, the last 24 hours of Hisingen's own
  unified-log entries, the redacted API request history (now including gRPC
  status/message detail), refresh diagnostics with since-launch
  attempt/success/failure counters, recent remote-command audits, and database
  stats into a single versioned JSON file for bug reports. Vehicle identifiers,
  UUIDs, and credential-bearing substrings are replaced with placeholders before
  the file is written; only this process's logs are read, never other apps'.

- Every vehicle notification now names the car it is about: the vehicle's
  nickname (or brand fallback) appears in the banner subtitle across all
  alerts (charging events, warnings, security, software, service, and
  reminders), so multi-car households can tell banners apart at a glance.
- Notification sounds: urgent alerts (alarm triggered, vehicle warnings,
  rain with windows open, evening unlocked, openings left open) and charging
  problems now play a sound; routine informational banners stay silent. A
  "Notification Sounds" toggle in Settings → Notifications controls all of it.
- Quiet Hours (Settings → Notifications): hold non-urgent notifications
  during a configurable window (default 22:00–07:00) and deliver them when
  the window ends instead of dropping them; security-class alerts always
  break through.
- Per-vehicle muting ("Mute This Vehicle" for the active car): silenced
  vehicles keep their baselines advancing so un-muting never replays a burst
  of stale edge events, and lingering sustained timers are cleared on mute.
- New event types: charge-cable connect/disconnect confirmations and cabin
  climate start/stop notices, each with its own toggle.
- Tapping a notification banner now opens Hisingen focused on the tapped
  vehicle, switching brands first when the VIN belongs to the dormant
  account, instead of just bringing the app forward wherever it left off.
- Optional dock warning badge ("Warning Badge"): shows the number of vehicles
  currently reporting warnings or a triggered alarm while enabled.
- "Send Test Notification" button in Settings → Notifications renders a real
  sample banner honoring privacy mode, sounds, quiet hours, and the subtitle.
- A master "Notifications" feature toggle now sits at the top of the
  notification settings card; previously the flag was only reachable by
  re-picking a feature preset.
- All new notification copy is localized in Swedish and German; other
  languages fall back to English until translated.
- Notification posting logic is now unit-testable: the notifier talks to
  UserNotifications through an injectable dispatcher, and ten new tests cover
  posting paths that previously had no coverage: subtitle inclusion,
  privacy-mode bodies, service-due and sustained-latch persistence across
  relaunches, muted vehicles still advancing baselines, quiet-hours deferral
  with urgent bypass, warning-count callbacks, quiet-hour edge cases,
  frontmost-app presentation, thread-to-VIN parsing, and the fingerprint
  history including legacy-baseline migration.

### Changed

- Panel geometry now resolves through a single PanelLayout source: preset,
  custom override, density zoom, whole-point rounding, and the screen-fit
  clamp live in one testable place, so the popover window, the SwiftUI
  frames, and readouts can never disagree. Heights are clamped to what fits
  below the menu bar, which stops silent bottom-edge clipping of tall panels
  on small displays.
- The dropdown's SwiftUI tree reads panel settings via AppStorage, so preset,
  custom-slider, and density changes invalidate natively and resize with a
  short animation instead of waiting for the refresh round trip; scroll
  positions and disclosure state survive resizes.
- The floating charging mini-panel follows the dropdown's Content Density
  choice, and reopening it applies the scaled width.
- Cabin-air button row height raised to match the other remote-command rows.
- Logging overhaul: every logger is now created through a single AppLog factory
  (CI-guarded), Polestar's category renamed `api` → `polestar-api`, remote-command
  execution and all previously-silent failure paths (command failures, sign-out
  revocation, live-stream drops, preference migration) now log with structured
  error detail instead of localizedDescription, and unrecoverable database
  failures use the `.fault` level. Server-supplied error strings are scrubbed
  before public logging. Refresh round trips, including initial session
  establishment, emit os_signpost intervals for Instruments.
- API diagnostic store: entries retained for 24 h / 2,000 records with a 32 MB
  cumulative payload budget so the archive stays bounded, persisted across
  relaunches (redacted data only, flushed on quit), timestamped at request start
  so exports correlate with the unified log, and error types now carry enum
  payloads and codes (`server(statusCode: 503)`) rather than bare type names.
  Update checks are recorded as first-party `.hisingen` traffic; CDN image
  fetches and Apple geocoding are deliberately excluded and documented as such.
- The old payload-only "Export Redacted API Data" button was replaced by the
  full diagnostic bundle export; the export UI is localized in all app languages.
- The default Hisingen Glass theme now renders as a true Apple Liquid Glass
  surface: the popover's opaque backing is cleared so its translucent material
  samples the real desktop and windows behind it rather than a solid panel,
  layered with a specular top-light wash and a soft amber-tinted vignette
  (a neutral dark falloff in dark mode). Frosted-material cards now read as
  raised glass layers floating over the see-through window. All other themes
  keep their opaque canvas.
- Tyre status presentation reworked to be honest about what the provider
  reported. The summary pill now distinguishes "Check Pressure", "Everything
  looks good", partial "No warnings reported", and "Data unavailable"; per-tyre
  pills combine a direct pressure reading with any warning level ("35.0 psi ·
  High"); colors follow the reported severity (red critically low, orange
  low/high, green explicitly OK, muted when unreported) instead of a binary
  warning flag; the vehicle outline rolls each axle up to the worst reported
  level rather than treating unknown as healthy; and the card title reflects
  whether the vehicle reports numeric pressures ("Tire Pressure") or only
  warning levels ("Tire Status (iTPMS)").
- README rebuilt around reader tasks: table of contents, FAQ, troubleshooting,
  known limitations, roadmap and non-goals, plus contribution and support
  sections, alongside an expanded Units list documenting every selectable unit.

- Urgency model for every notification: urgent banners post with the
  time-sensitive interruption level (and bypass Quiet Hours), background
  chatter such as stale telemetry, service due, slow charging, and software
  updates posts passively and silently, and charging problems get an audible
  active-level banner.
- While Hisingen is the frontmost app, routine banners now drop silently into
  the notification list instead of popping over the window; time-sensitive
  alerts still surface.
- Remote-command result notifications: successes still self-dismiss after
  five seconds, but failures persist until dismissed and carry the active
  vehicle's name as their subtitle.
- Private notification mode keeps bodies anonymous now that subtitles identify
  the car: charging banners read "Started charging." / "Finished charging."
  instead of repeating the vehicle name, and low-battery/unlocked/plug-in
  copy follows suit.
- Software-update failure and installing banners include the version string
  when the provider reports one.
- The resume-schedule quick action on charging-interrupted banners now
  requires device unlock, matching the lock action's gate on write commands.
- Sustained conditions (openings left open, slow charging) are re-evaluated
  by a lightweight timer, so a car parked open still escalates even if the
  telemetry polling loop stalls.

### Fixed

- Switching vehicles or brands no longer logs the user out of their Volvo
  account. `RefreshCoordinator` default credential reader closures were
  previously hardcoded to Polestar Keychain accounts, passing the Polestar
  refresh token to `volvoAPI.restoreSession()` on subsequent token refreshes or
  car selections, which was rejected with `invalid_grant` / HTTP 401.
- Session restoration failures in `VolvoAPI.restoreSession` and
  `PolestarAPI.restoreSession` no longer destroy stored Keychain credentials.
  Tokens are safely preserved across transient authentication errors or
  mismatches, and are only removed upon an explicit user sign-out.
- `RefreshCoordinator` default token readers and password clearing now
  dynamically evaluate `api.brand`, reading `readVolvoSessionToken()` for
  Volvo and `readSessionToken()`/`readPassword()` for Polestar.
- Provider sign-out and account credential changes now scope local state
  clearing strictly to vehicles belonging to that provider rather than wiping
  the entire multi-brand SQLite database.
- Opening the dropdown no longer uses a stale size after the panel preset was
  changed externally while the popover was closed: geometry is re-resolved on
  every open.
- Switching between two vehicles on the same brand account no longer locks the
  switcher after one use. The visible active-car marker synced only from
  session-level events while the coordinator compared its own stored VIN, so
  the two guards vetoed every follow-up switch in opposite directions;
  selection idempotence now lives in one place, the marker follows user intent
  immediately, a failed or raced selection retries briefly instead of parking a
  signed-in user on "Open Settings to sign in.", each user-initiated attempt
  gets a fresh retry budget rather than inheriting an exhausted one, and an
  unresolved switch is reported as `vehicleSwitchPending` in exported
  diagnostic bundles so support data can distinguish a pending switch from an
  idle app.
- Polestar vehicle identity is now stored per VIN instead of on the shared
  "currently selected car" slot. Model name, model year, registration number,
  paint, upholstery, wheels, packages, and render images are keyed by VIN, so
  telemetry for one car can no longer pick up another car's details while the
  background garage scan cycles through the account's vehicles. The race-prone
  selected-car post-check and its cached-discovery recovery shim became
  unnecessary and were removed with it.
- Switching vehicles no longer risks tripping provider rate limits immediately
  afterwards, which read as the app losing connection until re-signing-in.
  Selecting an already-discovered vehicle no longer repeats a discovery round
  trip (it is a local pointer move), the background garage scan no longer runs
  right after a switch or burns a further discovery re-selecting the previous
  car, and a switch attempted during an active rate-limit pause posts a
  notification instead of vanishing silently when the panel is closed.
- Polestar remote commands no longer require the target vehicle to be the
  currently selected one. The background garage scan temporarily re-points the
  shared selection while refreshing other vehicles, which could make a valid
  lock or climate command fail with "missing context" mid-scan; commands
  address their vehicle explicitly by VIN and now only check that it belongs
  to the signed-in account.
- A scheduled session-retry timer that fired while another request was still
  in flight no longer disappears silently. Direct triggers (launch, wake,
  network restore, manual refresh) keep yielding to in-flight work, which
  rearms itself; the timer path now retries shortly instead of dropping the
  attempt, where previously one busy request could stop all automatic session
  recovery until the next manual interaction.
- The background garage scan no longer races manual vehicle switching: it
  stands down if the user changes cars mid-scan (previously flipping the shared
  provider selection under an in-flight switch), restores the pre-scan
  selection only when it is still current, and skips scanning entirely while a
  refresh or rate-limit pause is active so interactive requests are never
  starved.
- North American units are now applied across the board. The start-climate
  confirmation and biometric prompts show the setpoint in the selected
  temperature unit (°F instead of a hardcoded °C), the History dashboard's
  seasonal efficiency buckets relabel to °F thresholds, the cabin temperature
  trend chart converts plotted values and labels its axis, average trip speeds
  show mph when miles is selected, and the Info tab's Fuel Level and Average
  Consumption rows honor the gallon and MPG selections. README's Units list
  documents every selectable unit including Fahrenheit and PSI.
- Polestar 2 tyre status no longer sticks on "Unknown" while the car is
  healthy. The backend omits proto3 zero/unset values, so an all-clear health
  report carries explicit 1s for every other category (fluids, lights, 12 V)
  while the tyre-warning quadruple is absent entirely, which parsed as
  unknown and kept the tyre card at "Unknown" forever. Within such a
  substantive payload, missing tyre fields now read as "no warning", verified
  against a live vehicle; empty or truncated payloads still stay unknown,
  guarded by a regression test built from the live capture.
- Enabling only some notification toggles no longer skips requesting system
  permission: five toggles (openings left open, service due, stale telemetry,
  slow charging, plug-in reminder) were missing from the authorization check,
  leaving users who picked just those with silent, never-delivered alerts.
- The service-due banner no longer refires after every relaunch while the
  condition persists: the was-due state is persisted per VIN rather than kept
  only in memory.
- "Vehicle left open" and stale-telemetry latches survive relaunches, so a
  restart mid-condition no longer duplicates the banner.
- Charging-transition deduplication keeps a short fingerprint history instead
  of a single slot: two events emitted by one evaluation (e.g. fault plus
  low battery) previously overwrote each other's fingerprint, letting a
  replayed sample double-post the first event. Existing persisted baselines
  migrate losslessly.
- The account sign-in-required notice no longer suppresses the other brand's
  notice (the latch is per brand), always names the account that failed, and
  groups under its own thread.
- The charging-anomaly banner respects private notification mode: location
  names were previously posted in plain text regardless of the setting.
- v1→v2 preference migration carries the `.notifications` feature flag
  forward; upgrading installs could silently lose all alerts otherwise.
- Battery-percentage text in banners formats through the selected locale.

## [1.2.1] - 2026-08-22

### Added

- Notification quick actions: an evening-unlocked banner offers a Lock button
  and an interrupted-charging banner offers Resume Schedule. Actions route
  through the same capability gates as the in-app controls and act only on
  the currently selected vehicle.
- A parameterized Set Charge Target shortcut intent and a Where Is My Car
  intent returning the last reported position plus a map link from local
  cache only, with a matching hisingen://charge-target URL route.
- Custom date-range option in the History dashboard alongside the fixed
  7-day/30-day/all periods.
- Projected next-service estimate combining the vehicle's own service
  countdowns with the observed km/day rate from odometer history.
- Full local-history JSON backup export (all tables, all vehicles) in
  Settings → Storage; coordinates included only when location history is
  opted in, with deliberately no import path.
- Per-session raw-sample CSV export for charging curves.
- Connectivity & Wake card: why the car is currently awake, network and
  signal level, a signal-history sparkline, and recent wake reasons, built
  from locally recorded connectivity samples (Polestar platforms).
- Cabin temperature trend chart for digital-twin climate platforms, with
  dashed setpoint overlay; hidden on vehicles that never report it.
- Estimated lifetime charging cost per distance in the History overview,
  clearly labeled as estimated.
- Optimised-charging mode names (intelligent timer vs price-optimised) on
  charge-location rows when the backend reports one.
- Max Heat preconditioning macro (30 °C setpoint) alongside the temperature
  slider on platforms accepting explicit temperatures. The backend exposes no
  dedicated defroster field, so this is honestly labeled as heat rather than
  defrost.
- Screenshot Privacy Mode (Settings → Appearance): VIN, plate, and
  coordinates render as placeholders across the app while enabled, so shared
  screenshots stay safe.
- System Spotlight publication of vehicle state: searching the car's nickname
  shows battery/range/charging at a glance; entries are wiped on sign-out and
  contain no VIN.
- Amp-limit preset chips (6/8/10/13/16 A) beside the charging-current slider;
  presets outside the vehicle's advertised range are hidden.
- Floating always-on-top charging mini-panel (optional, Settings → Appearance)
  showing SoC→target, power, and ETA without activating Hisingen; position is
  remembered and it closes on unplug.
- Reorderable Charging-card detail rows from Settings; unlisted rows keep
  their default position, so a partial order is safe.
- Fuel fill-up logging for hybrid and combustion owners (volume, price,
  odometer); fill-ups are included in lifetime cost-per-distance so PHEV and
  ICE economics are complete rather than silently electric-only.
- Reverse-geocoded street address on the parking-location card, with GPS
  coordinates kept below as the precise fallback. Both respect Screenshot
  Privacy Mode.
- Failing-cable hint: completed sessions at a named location whose peak power
  falls far below that location's own norm trigger an "unusually slow
  charging" notice. Requires three comparable prior sessions, so first visits
  never fire it.

### Changed

- Menu bar charging countdown now targets the configured charge level
  ("72→80 · 25m") instead of always counting down to 100 %.
- Polling stretches to a 15-minute floor while the vehicle reports itself
  unavailable (asleep/power-saving), returning to normal cadence on wake.
- Telemetry rows record whether a consumption figure is kWh/100 km or
  L/100 km, so combustion history can never be misread as energy data going
  forward.
- Chart colors follow theme tokens instead of hardcoded hues, keeping
  multi-series cards readable under monochrome themes.
- Vehicle nicknames appear in notifications and Shortcuts responses instead
  of the generic brand name (Spotlight already used them).
- Snapshot encoding moved to a clustered fuel/engine layout (`fuelSystem`)
  with flat-key decode compatibility, so existing persisted snapshots keep
  loading while new writes use the nested form.
- Polestar authorization extracted behind a replaceable
  `PolestarAuthorizationCodeSource` seam (scripted PingFederate conformer
  today), containing provider-markup changes to one type.
- `VehicleDatabase` persistence split into themed extensions (sessions,
  telemetry, trends, health, fuel, exports, command audits) for navigability;
  no behaviour change.

### Fixed

- Fallback code signing and packaging in the release workflow when Apple
  Developer ID certificates are not configured.
- Defaulted the Polestar public render-CDN key in `Scripts/inject-secrets.sh`
  to the documented public AppSync key.
- Updated all GitHub Actions workflow pins to their latest verified immutable
  commit SHAs.
- Cleared four compiler warnings: a stray `await` on a synchronous call, a
  MainActor-isolated logger captured from a Sendable closure, the deprecated
  single-parameter `onChange`, and an unused binding.
- Full test suite migrated to Swift Testing; the previous XCTest files cannot
  compile on the current toolchain.

## [1.2.0] - 2026-08-22

### Added

- Added a dedicated History dashboard with 7-day, 30-day, and all-time views,
  locally inferred and grouped journeys, distance charts, charging trends,
  command outcomes, summary metrics, optional map endpoints, and trip CSV export.
- Added persistent Polestar server-streaming gRPC connections for battery and
  exterior changes, with visible connection state, exponential reconnect, and
  scheduled polling retained as a reliability fallback.
- Added background refresh for every authenticated Polestar and Volvo account
  so the unified Garage contains current multi-provider vehicle snapshots rather
  than only a cached vehicle from the inactive provider.
- Added a transparent calculated battery State of Health estimate using observed
  charging-power integration, current range, long-term consumption, age, and
  mileage signals. Every SoH surface and export identifies it as calculated, not
  a BMS measurement, and reports signal weights and confidence.
- Added VIN-specific usable-capacity and WLTP references in Settings for exact
  vehicle variants; user-entered references are visibly distinguished from
  provider telemetry and static model-family data.
- Added Shortcuts for vehicle status, charging status, recent trip summaries,
  flashing lights, and honk-and-flash, plus provider-result waiting for command
  shortcuts and links to locally audited outcomes.
- Added complete information tooltips throughout the vehicle, diagnostics,
  charging, software, warranty, settings, and capability views.
- Added user-selectable pressure units, including PSI and kPa, alongside the
  existing distance and temperature preferences.
- Added a user-editable, VIN-scoped warranty in-service date for providers that
  do not supply verified warranty dates.
- Added local dismissal and restoration for stale vehicle-software failure
  events without claiming that the event was cleared on the vehicle.
- Added explicit data-provenance tracking for tyre, fluid, exterior-light, and
  low-voltage-battery warnings.
- Added Volvo engine diagnostics and explicit running/stopped state handling.
- Added redacted API diagnostic export and expanded diagnostic controls for
  investigating provider compatibility without exposing credentials or vehicle
  identifiers.
- Added neutral unavailable gauges and widget states for missing energy data.
- Added official Volvo Energy API v2 field/unit decoding, nested capability parsing,
  charging type and charger-power state, mileage normalization, altitude, and
  command-accessibility reasons.
- Added exact Volvo per-VIN remote-command capability probing and reduced-guard
  locking, engine start/stop, standalone honk, staged-unlock handling, and
  opt-in approval-gated OAuth scopes.
- Added real Apple Shortcuts handoffs for supported Volvo lock, authenticated
  unlock, and climate commands; shortcuts no longer claim success before a
  provider command is sent.
- Added local remote-command auditing with provider outcome, failure detail,
  duration, and recent activity display.
- Added typed drive-history retrieval and an activity summary in Vehicle Info.
- Added per-vehicle CSV exports for drive telemetry and remote-command audits.
- Added electric-consumption units for kWh/100 km, kWh/100 mi, and mi/kWh.
- Added configurable notifications for doors/windows left open, upcoming
  service, stale telemetry, and unusually slow charging.
- Added explicit last-known-data category and source-age labels when a partial
  provider refresh retains older values.
- Added an opt-in precise-location history preference; historical coordinates
  and charging-location labels are excluded by default.
- Added a unified Garage summary for cached vehicles across both provider
  accounts, with one-click same-brand selection and cross-brand switching.
- Added regression coverage for provider warning provenance, software-event
  dismissal, unit formatting, Volvo engine decoding, and model-reference range
  comparisons.
- Added a local cabin air-quality history: samples are recorded during normal
  refreshes, a trend chart appears on the CleanZone card, and history is
  exportable to CSV alongside the existing charging, battery-health, trip, and
  command exports.
- Added notifications for the software-update states between "available" and
  "completed" (scheduled, downloading, and installing), so a pending install
  isn't silent.
- Added a Settings toggle for the low-battery plug-in reminder notification,
  which previously fired by default with no way to see or disable it.
- Added automatic retention for charging-session, battery-health, and
  remote-command-audit history (previously only charging samples and drive
  telemetry were ever pruned, manually).
- Added a browser-based sign-in for authorizing Polestar remote commands
  ("Authorize Remote Commands" in Settings), separate from the account
  sign-in.
- Added ADR-0010 documenting why biometric confirmation defaults off for
  routine remote commands.
- Added Polestar saved charge-location management: create a location at the
  car's current position, rename it, set its per-location charging-current
  limit and minimum charge level, toggle optimised charging, and delete it,
  all through the vehicle's own Chronos charge-location service with wire
  shapes cross-checked against independent implementations. Controls appear
  only after a fetch returns locations, so unverified platforms show nothing
  rather than controls that may not exist.
- Expanded the History dashboard with charging-curve drill-down (charge level,
  power, voltage, and current traces with session picker), 10–80% charge-time
  estimation, idle-tail detection, charging-loss and tariff-aware cost
  estimates, energy-by-time-of-day breakdown, seasonal efficiency split,
  monthly mileage buckets, battery-health slope and next-10,000 km projection,
  remote-command success statistics, data-coverage confidence labels, an air
  quality trend card, and CSV exports for air quality, telemetry, battery
  health, and charging sessions alongside trips.
- Added ADR-0011 documenting the two-OAuth-client constraints behind Polestar
  sign-in: why the telemetry client cannot use a standards-compliant browser
  handoff today, what would trigger redesigning it, and why the password path
  is treated as accepted risk rather than silently carried.

### Changed

- Trip persistence now supports combustion, hybrid, and electric vehicles and
  groups adjacent movement samples into journeys separated by parked periods.
- Calculated SoH milestones now use explicit `calculated-v2` provenance; older
  inferred rows are migrated to `legacy-estimate` instead of being mislabeled
  as measured data.
- Charging-energy estimates now honor the same VIN-specific usable-capacity
  reference used by the SoH calculation.
- Condensed the five-tab navigation and added a live-stream status indicator to
  keep the expanded dashboard readable within the menu-bar popover.
- Reworked the Polestar 2 and Polestar 4 vehicle presentation, perspective
  selection, door/opening highlighting, and menu-bar status presentation.
- Replaced the ambiguous unlocked padlock with a clearly differentiated open
  lock symbol and stronger unlocked-state styling.
- Climate and weather text now respects the selected temperature unit, wraps
  within the available viewport, and exposes the complete value through help
  text where appropriate.
- Vehicle distance, trip, range, pressure, and temperature formatting now use
  the selected application units consistently.
- Volvo remote controls now derive support from the official command-list
  endpoint instead of model-wide assumptions.
- Volvo charging power now honors the API's watts unit rather than treating
  every value as kilowatts, while legacy kW payloads remain compatible.
- Renamed the misleading `Body Style` door count to `Door Sensors Reported`.
- Charging current draw and the configured charging-current limit are now
  represented separately.
- Charge target and current-limit controls now wait for provider values instead
  of presenting invented defaults.
- Climate temperature in Controls is now identified as a saved
  preconditioning command setpoint rather than live cabin telemetry.
- Battery capacity and WLTP figures are now labeled as provider-reported or
  model-reference specifications as applicable.
- Replaced the misleading Range Efficiency health rating with the factual
  `Current Range vs Model WLTP` comparison.
- Charging-session energy is now labeled as estimated when derived from SOC and
  model-reference capacity.
- Capability inspection now distinguishes `not reported` from `not supported`.
- Software fields from Polestar responses are labeled as
  backend-reported and unverified instead of authoritative installed versions.
- Updated the product website, design documentation, screenshots, and gallery
  asset names to match the current interface.
- Authorizing Polestar remote commands now happens through a real browser
  sign-in instead of Hisingen submitting the account password to the login
  form itself; the previous silent password-based re-authorization path was
  removed, so a signed-out command session now requires a one-time browser
  step rather than resolving itself invisibly.
- The battery-pack description shown in Vehicle Info now derives its kWh
  figures from the same computed capacity values shown elsewhere in the app,
  instead of separately hardcoded numbers that could drift out of sync with
  them.
- Volvo's tyre-status card now explains that Volvo reports a warning level
  per tyre rather than an exact pressure reading, matching what the API
  actually returns.

### Fixed

- Fixed truncated Climate & Timers and ambient-weather content.
- Fixed information icons that had no hover help or click behavior.
- Fixed warranty cards fabricating expired coverage from inaccurate assumed
  in-service dates.
- Fixed stale or ambiguous software-update events appearing as an active vehicle
  failure indefinitely.
- Fixed doors, windows, charge lids, and other openings being counted together
  as the vehicle's body-style door count.
- Fixed mirrored or out-of-view doors sharing indistinguishable hover
  highlights in the vehicle visualization.
- Fixed Auto Trip and other vehicle distances bypassing the selected distance
  unit.
- Fixed missing tyre responses being synthesized as four healthy tyres.
- Fixed absent fluid, lighting, low-voltage-battery, AQI, CleanZone, fuel,
  climate, engine, battery, and tyre data being displayed as healthy, zero, or
  another fabricated value.
- Fixed Volvo engine status treating every unknown response as stopped.
- Fixed Volvo fuel percentage estimation assuming a 60-litre tank.
- Fixed Polestar charging-current limits being shown as live current draw.
- Fixed widget snapshots showing a missing battery percentage as 0%.
- Fixed model-year, battery-capacity, warranty-distance, charge-target, and
  notification fallbacks that could leak invented numeric values into the UI.
- Fixed duplicate calculated charging rows and removed unsupported battery
  degradation and range-health claims.
- Fixed tyre-pressure warnings never reaching the general vehicle-warnings
  notification; a flagged tyre was already visible in the app but had no
  path into the notification the same warning class otherwise fires.
- Fixed a self-contradicting Polestar 4 battery-pack description that stated
  two different capacities ("100.0 kWh" and "102 kWh") in the same sentence.
- Fixed climate-timer editing being unreachable in practice: only
  delete-then-recreate worked despite an "Edit Schedule" label in the UI.
- Fixed signing out of a vehicle leaving orphaned charging-sample and
  remote-command-audit rows behind instead of clearing them with the rest of
  that vehicle's local data.
- Fixed a shared HTTP-response-reading utility always throwing Polestar's
  error type, even on the Volvo request path, which meant a Volvo-specific
  `catch` for a too-large or network-failed response could never match.
- Fixed the Settings "Test Connection" button reporting success and a
  latency figure without making any network request.
- Fixed the Polestar gRPC charging-state field being decoded by reading the
  raw wire value as a position in a hardcoded array instead of matching it
  explicitly; a future backend change that inserts or reorders a case could
  have silently relabelled a known charging state as the wrong one.
- Fixed Volvo's "Direct tyre-pressure values" capability showing as
  perpetually "backend dependent" instead of a definitive unavailable;
  Volvo's tyre API is indirect (inferred from wheel-speed-sensor imbalance)
  and has no numeric-pressure field on any model, so this can never resolve
  through a live probe and belongs in the static baseline. Tyre *warning*
  status (OK/low/very low/high) is unaffected and remains fully supported.
- Fixed Polestar 2 tyre pressures being hard-blocked as permanently
  unavailable off a single reference-car capture: the capability now probes at
  runtime, and the health parser scans neighbouring protobuf fields for a
  coherent pressure quadruple when the documented positions are empty, so
  firmware or model-year variants that report values elsewhere start working
  without an app update. The capability matrix also explains the difference
  between numeric kPa readings and warning-level indirect TPMS.
- Fixed signing out leaving Polestar session-scoped caches behind; OTA
  software ids and states, vehicle-advertised charging limits, and cached
  exterior snapshots survived into the next account sign-in on the same Mac,
  potentially mixing one account's vehicle state into another's.
- Fixed charge-target and charging-current commands being validated against
  hardcoded ranges instead of the bounds the vehicle itself advertises;
  rejections now name the vehicle-specific limit rather than failing opaquely
  server-side.
- Fixed combustion vehicles' fuel consumption (litres/100 km) being formatted
  as electric consumption (kWh/100 km) in detected-trip lists.

### Removed

- Removed an unused widget scaffold that compiled but had no widget extension
  target, so it could never appear in macOS's widget gallery; it only read as
  a shipped feature while doing nothing.

### Security and CI

- Repaired Swift CodeQL builds by removing incompatible whole-module
  optimization from the manually traced build.
- Upgraded CodeQL, Dependency Review, Pages, Node setup, artifact, checkout,
  cache, and provenance actions to current immutable commit pins.
- Added one shared Xcode-selection script across CI, security, live integration,
  and release jobs to avoid runner-image/toolchain drift.
- Hardened Volvo build-secret generation so credentials are passed to Python via
  the process environment rather than interpolated into executable source.
- Migrated the Polestar account email from cleartext `UserDefaults` storage to
  a device-only Keychain item, including safe migration of existing installs.
- Rebuilt Apple Maps and Open-Meteo coordinate URLs with explicit HTTPS URL
  components, resolving the open CodeQL cleartext-transmission findings.
- Added workflow linting, shell linting, deterministic test/build validation,
  release artifact checksum verification, immutable action pins, restricted
  token permissions, and non-persistent checkout credentials throughout CI.
- Hardened release preparation with strict semantic-version validation,
  monotonic version checks, required changelog entries, explicitly dispatched
  CI/security validation for release pull requests, notarization validation,
  and build-provenance attestations.
- Moved the Polestar public vehicle-image API key out of a plaintext source
  constant into the same build-time-injected, obfuscated pattern already
  used for the Volvo developer secrets, with a working built-in default so
  vehicle images function without any configuration.
- Documented the actual Keychain accessibility level in ADR-0004 (it
  previously stated a stricter level than the implementation has ever used).
