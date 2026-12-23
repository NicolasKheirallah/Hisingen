# Using Hisingen

This guide covers day-to-day use of the Mac app after you have [connected a car](install.md). The [product tour](product-tour.md) shows the same screens with sample data.

- [The four tabs](#the-four-tabs)
- [Multiple vehicles](#multiple-vehicles)
- [Notifications](#notifications)
- [Log and reports](#log-and-reports)
- [macOS integration](#macos-integration)
- [Customise the app](#customise-the-app)
- [Your data](#your-data)
- [Privacy](#privacy)

## The four tabs

| Tab | What it is for |
|---|---|
| **Now** | The car's current state, and the controls you choose to keep there |
| **Plan** | Departure checks, charging prices, schedules, routines and remote controls |
| **Log** | Charging sessions, trips, trends and reports |
| **Car** | Specifications, health, location and what the car supports |

Press ⌘1 to ⌘4 to switch tabs, ⌘R to refresh, ⌘, for Settings and ⌘K for the command palette, which finds pages, vehicles and commands by name.

### Check how old a reading is

Select the time under the vehicle name in **Now** to open **Reading Freshness**. It shows when Hisingen last asked the provider and, where known, when the car reported each reading. A parked car can go a long time without reporting.

**Since last visit** compares battery level, range, charging and warnings with the last time you looked. Hisingen keeps the comparison in memory only.

### Check a departure

In **Plan**, select the departure time to preview another date and time. **Reset** returns to the next scheduled departure. The preview sends no commands and does not change the charging schedule.

**Compare charging times** in the price card compares windows by cost. The comparison assumes constant power and adds 10% for charging losses. If you enter your solar panels in the Charging Planner settings, **Most solar** shows the window with the highest estimated panel output. Solar figures are upper limits, because other household use is not subtracted.

### Find a setting

**Search settings** finds a page or a row by what you type, such as "authorize", "units" or "sleep". Clear the search to see the pages you changed recently. **Accounts → Connected Services** lists your charger, meter and electricity supplier with their last contact times. **Privacy & Data → System permissions** shows what macOS allows Hisingen to do.

## Try it without a car

**Try with sample data** on the sign-in screen, or **Demo mode** in Settings, restarts Hisingen with an invented car. It contacts no vehicle service, raises no alerts and is never remembered as one of your cars. **Exit demo** restarts again and removes anything you entered on the sample car.

## The parking map

The parking location card on **Car** maps the last reported position and says how old it is. The map is drawn by Apple Maps, so Apple receives the area it shows. With Screenshot Privacy Mode on, the map and address are hidden and only the age is stated.

**Show range circle** draws the range the car reports as a straight-line radius, less the reserve you choose. It does not follow roads, so the area you can drive to is smaller.

## Multiple vehicles

One garage can hold several cars across Polestar and Volvo. Each brand has its own sign-in. Each car keeps its own history, charging baseline, nickname and settings, and switching cars does not mix them.

Switch cars from the panel, the menu bar or the keyboard. Signing out a car is described under [Sign out](#sign-out).

### Volvo's new sign-in system

Volvo has moved to a new sign-in system. A session from the old one does not carry over, so sign in once more in Settings after you update. Select *Remember me* on Volvo's page, or the session ends with the browser login.

If you use your own developer application, check its client ID. IDs that start with `vid-` use the new system. IDs that start with `dc-` use the original one, which Volvo says stops working after 31 January 2027.

### See only what needs a look

Right-click the menu bar icon and open **Exceptions**. It lists new and cleared warnings, stalled charging plans and stale readings for every car, and opens a car's details when you choose it. It reads **All Clear** only when every car was checked, and **Unknown** otherwise. **Mark Warnings as Seen** resets what counts as new.

## Notifications

Choose what you want to hear about in **Settings → Notifications**. What is available depends on what the car reports.

| Group | Examples |
|---|---|
| Charging | Started, completed, interrupted, or unusually slow for that location |
| Battery | Low battery, and a reminder to plug in |
| Security and weather | A parked car left unlocked, or rain expected or falling while a window or the sunroof is open |
| Health and service | Tyre and vehicle warnings, service due within 30 days or 1,000 km |
| Climate | A session that is about to end, or a battery too low for climate |
| Electricity prices | Cheap windows, tomorrow's prices and a price level you set |
| Account | The session has ended and you need to sign in again |
| Summaries, off by default | Daily, weekly or monthly |
| Convenience mode, off by default | The car has been left in convenience mode for 30 minutes, which can drain the 12 V battery |

Mute a car, or set quiet hours, to hold alerts back. Some banners have buttons, such as **Lock** or **Resume Schedule**. **Private Notification Banners** hides the details.

A condition, such as a door left open or a vehicle warning, alerts once. Repeats for the same car join an open incident, listed under Notifications, until a fresh reading shows it has recovered. After that a new occurrence alerts again.

### Alerts on your phone

Hisingen can send the same text to your phone. The Mac must be awake.

- **ntfy:** choose a topic name that is hard to guess, because anyone who knows it can read the alerts. You can use your own server and an access token.
- **Home Assistant:** uses the connection from [Home charging](home-charging.md#connect-through-home-assistant) and the companion app's action, such as `notify.mobile_app_my_phone`.

**Send only a generic message** is chosen for each service, with a lock screen preview. The phone then gets only "Hisingen" and "Open Hisingen for details.". **Private Notification Banners** turns it on for every service.

### Reminders

Service, tyre and low-battery warnings have an **Add Reminder** action that writes to your default list in macOS Reminders. The plug-in alert can also create a reminder by itself, once you turn on **Also Add to Reminders**. Hisingen does not create the same reminder twice in a day.

## Log and reports

Charging sessions are recorded only when **Store charging history** is on under **Settings → Privacy & Data**. It is off by default.

### Search

Press ⌘F in **Log** to search trips, charging sessions, commands and changes in the current period. **Save** keeps a search for that car.

### Charge level chart

The chart at the top of **Log** shows where each charge started and ended. Choose how it is drawn in **Settings → Appearance → Panel → Charge level chart**:

| Choice | Shows |
| --- | --- |
| **Automatic** | Daily range bars for periods up to 45 days, charging habits for longer ones |
| **Daily range bars** | Each charge from start to end level, on the day it began |
| **Battery timeline** | Charges as solid lines, with an estimated dashed line between them |
| **One bar per charge** | The latest 60 charges, evenly spaced |
| **Charging habits** | How many charges start and end in each fifth of the battery |

Point at a bar or line to read its time and levels.

### Reports saved to a folder

Under **Settings → Automation → Recurring Report**, **Choose folder…** also writes each finished period of the selected car as a text file. There is one file per car and period, named with the period and a short code instead of the VIN. Privacy Mode applies to the contents. If the folder cannot be reached, Hisingen says so once, keeps trying and then writes up to 12 missed periods. It never creates the folder itself.

### Ask your history

**Ask your history** answers distance, trips, charges, energy delivered and charging cost for a day, week, month, year or the last 30 days. A question only chooses those two pickers, so no service receives it and every figure comes from the same report as the History card. The answer lists the records it used. Questions about averages, extremes, places, trip purposes or comparisons are not supported and say so. English is understood beside the app's language.

### Year in review

**Year in review** on the period report card adds up one calendar year. The sheet shows exactly the text that **Copy** and **Export…** produce: totals only, with no car name, VIN, place or trip label. It lists the months that have no records, and says how many charges have a known cost.

### Charts from the keyboard

Press Tab to focus a History, house energy, electricity price or solar chart. The value you land on is shown in the chart, and VoiceOver reads it with its unit, its source and the length of any gap before it. VoiceOver also lists these as actions on the chart.

| Key | Goes to |
|---|---|
| Left, Right | The previous or next reading |
| Up, Down | The next or previous peak |
| G, Shift-G | The next or previous missing interval |
| Home, End | The oldest or newest reading |
| D | A date you pick |

### Chart views

Most other charts have a menu above them that switches how the same data is drawn. Each chart remembers its own choice, and the choices are part of a settings export.

| Chart | Views, with the first one shown unless you choose another |
| --- | --- |
| Driving patterns | Weekday by hour, trips by hour, weekdays and weekends |
| Distance | Distance bars, calendar, running total against last month |
| Consumption | Readings over time, range by week, distribution |
| Consumption vs temperature | Average by temperature, every trip, range by temperature |
| Monthly consumption, adjusted for weather | Monthly lines, actual and adjusted, extra use from weather |
| Energy use by month | Stacked energy, share of each month, one chart per use |
| Odometer | Readings over time, this year and last year |
| Monthly distance | Month by month, same month last year |
| Charging curve | Power and price, curves over time, power by charge level, energy and price |
| Charging by month | Price per kWh, energy and cost, home and public |
| Charging by location | Compare places, energy by place, cheapest place first, share of energy and cost |
| Battery level | Daily low and high, readings over time, time in each range |
| Battery health | Loss with distance, trend with spread, readings over time, health by distance |
| Tyre pressure | Car from above, one chart per tyre, readings over time, latest and recommended |
| Cabin air quality | Readings over time, day by day, share of readings |
| Cabin temperature | Readings over time, time to reach the setpoint, daily low and high |
| Recording coverage | Hours per day, hour by hour |
| Fuel economy and fuel price | Readings over time, then cost per distance or price against your average |
| Electricity price | Cheapest period, price bars, cheapest hours, price with sun and plan |
| Signal strength | Readings over time, share at each strength |
| House energy, in **Settings > Electricity** with Tibber connected | Against your usual use, then days, months and price levels |

Some views open with a sentence that sums up the chart. It appears only when the readings support it:

| Sentence | What it needs |
| --- | --- |
| Steady power, and where it slows | At least five power readings, most of them within a tenth of the typical power |
| Cheapest 4 hours | At least eight hours of prices that differ. The four hours are in a row |
| A low tyre | A low-pressure warning from the car, or a reading a tenth under the recommended pressure |
| All tyres look normal | A recommended pressure and a reading close to it for all four tyres, and no warning from the car |
| Battery loss per distance | Four estimates over 5,000 km. The dashed projection needs 10,000 km and is a straight line, not a promise |
| House use against usual | Five finished days in the last week and seven before it |


- The temperature charts need trips that carry their own consumption, which means trips you logged or imported. The car reports only a long-term average, so detected trips have none. The temperature comes from the detected trip the logged one was driven inside.
- **Time to reach the setpoint** is measured while Hisingen is open. It keeps a cabin reading every few minutes until the cabin settles, and fills up from now on because older readings are an hour apart.

### Charging sessions

Expand a session to see its details and curve. Open **Details** under the curve for current, voltage and the slider. Use the slider or the arrow keys to read each sample. **Home and public charging** compares sessions in the current selection, and averages the price over energy with a known cost only. Amounts in different currencies are not added together.

### Period report

**Period Report** covers a week or a month: distance, energy delivered and ownership costs. Copy it, export it as text, or press ⌥⌘C to compare two periods or two cars.

| Figure | How it is worked out |
|---|---|
| Ownership costs | Recorded charging, maintenance, insurance and estimated loss in value. **Entries with costs** shows how many entries had a price |
| Trip costs | Distance, the consumption the car reported, and your rate. This is a second estimate of the same energy, so it is not part of the ownership total |
| Maintenance and insurance | The entries you add to the maintenance log. The car does not supply them |
| Depreciation | The purchase price, date and yearly decline you enter. Hisingen does not estimate a market value |

A trip or session without the figures it needs shows no cost.

### Charging map

Open **Charging Map** under Charging by Location. Places with a known position are pinned and every place is listed with its cost in each currency. The eye button keeps a place off both the map and that list. Screenshot Privacy Mode hides the whole section.

### Trip map

An expanded trip shows its start and end, and a dot for each position recorded in between. No line joins them, because the road taken is not known. **Directions** opens Apple Maps' own suggestion.

### Due dates

Under **Period Report**, set the inspection, insurance and vehicle tax dates. Each has one reminder at 09:00 two weeks ahead while Hisingen notifications are on. **Renew for one year** and **Remove date** replace or cancel it.

### Tolls and parking

Expand a trip and choose **Add toll or parking**. A trip holds one toll, one congestion charge and one parking fee; saving again replaces the amount. Reports total them per currency and never convert or add them to the ownership subtotal.

### Parked loss

Under the battery level chart, parked loss counts only stretches between two unplugged readings with no trip, charge or long gap. It states the observed hours, how much of them has a temperature reading, and a weekly figure once two weeks have six observed hours each.

### Business trips

Mark a trip as **Business** or **Private**. The mileage log in the export menu produces a CSV of business trips with dates, places, reason, distance and the amount at your rate. **Add Trip** records a drive that Hisingen missed. Check what your tax authority requires before you file.

**Import Journey Log…** reads the CSV that a Polestar exports from the car. Each row is shown against the inferred trips before it is stored, and **Imported Files…** removes one import again. This has not been tried with a file from a car yet, so check the rows before you accept them.

## macOS integration

### Menu bar

Choose what the menu bar shows: battery, range, charging time, power, lock state or the icon alone. **Quick Controls** in the panel and the icon's right-click menu run common commands. A command that is unavailable is dimmed and gives the reason.

### Keyboard shortcuts

| Shortcut | Action | Works |
|---|---|---|
| ⌘1 to ⌘9 | Select a tab | In the panel |
| ⌘R | Refresh | In the panel |
| ⌘, | Open Settings | In the panel |
| ⌘K | Open the command palette | In the panel |
| ⌃⌥P | Show or hide the panel | Everywhere |
| ⌃⌥[ and ⌃⌥], or ⌃⌥1 to ⌃⌥9 | Switch vehicles | Everywhere |
| ⌃⌥D | Open the dashboard window | Everywhere |

You can change the last three in **Settings → General → Keyboard Shortcuts**. They need Accessibility permission from macOS.

### Widgets, Spotlight and Focus

- **Widgets:** add the vehicle status widget to the desktop in three sizes and choose a car for each one. The **All cars** widget lists every car with its charge and reading age, and marks readings older than a day. On macOS 26 and later there are also Control Center controls.
- **Spotlight:** search for the car's nickname to see its battery, range and charging state. The VIN is not in the index.
- **Focus:** the Hisingen Focus filter applies a vehicle and notification choice while a Focus is on.
- **Floating panel:** an optional small window shows progress while the car charges.

### Calendar

**Add to Calendar** on a schedule in **Plan** creates one event for its next start. Hisingen does not delete events it created, so remove an event yourself if you remove the schedule. To start climate before calendar events, see [Calendar preconditioning](automation.md#calendar-preconditioning).

### Automation

Schedules, triggers, Apple Shortcuts, links, AppleScript and the command line are covered in [Automation](automation.md).

### Accessibility

Controls work with the keyboard and VoiceOver. Charts have a spoken summary and support the VoiceOver chart rotor. Hisingen follows Reduce Motion, and its layouts adapt to larger text.

## Customise the app

### Themes

Choose from nine themes: Hisingen, Monochrome Precision, Heritage Blue, Nordic Night, Aurora Borealis, Charcoal Gold, Circuit Blue, Gothenburg Forest and Sand Dune. You can set a theme for each brand or car. Monochrome Precision and Heritage Blue draw on published design principles from Polestar and Volvo Cars and do not imply affiliation or endorsement.

**Create Theme** builds one from an accent colour and a light and dark background. Hisingen adjusts the colours where needed to keep text at a contrast of at least 4.5:1.

### Tabs and cards

In **Settings → Tabs & Cards** you can turn cards on or off, move them, reorder or hide tabs, and create tabs of your own. Settings always stays visible.

**Simple** mode there shows a short, fixed set of cards with every warning. Your own layout is not changed and returns in **Full** mode.

Turning off a card leaves its data requests on. When you turn off the last card that shows a reading that a report or rule uses, Hisingen names them and offers **Hide and Keep Reading** or **Hide and Stop Reading**. A row marked **Not reported** or **Not supported** has nothing to show for this car.

**Controls on Now** chooses the cards under the car: Locks, Climate, Charging, Air Cleaning, Windows, Honk & Flash and Tailgate. The first three are on by default. You can use one layout for every car or customise it per car. **Compact summary** hides the artwork.

**Saved layouts** stores an arrangement under a name. Applying one replaces your current tabs, cards and controls, so save the current arrangement first if you want to keep it.

### Panel size and text

**Settings → Appearance → Panel** has five panel sizes and a custom size. **Content Density** changes text size and spacing separately. Both are also in the icon's right-click menu.

### Units and language

Set units in **Settings → General**. Choosing miles also switches the other units to matching defaults, and you can change each one.

| Quantity | Units |
|---|---|
| Distance | km, miles |
| Temperature | °C, °F |
| Tyre pressure | kPa, PSI |
| Volume | litres, US gallons, imperial gallons |
| Fuel consumption | L/100 km, km/L, US MPG, imperial MPG |
| Electric consumption | kWh/100 km, kWh/100 mi, mi/kWh |

Hisingen follows the system language, or you can pick English, Swedish, German, Norwegian (Bokmål), Danish, Dutch, French, Spanish, Italian, Finnish, Portuguese, Polish, Simplified Chinese or Korean.

### Move your settings to another Mac

**Export Settings** and **Import Settings** copy appearance, feature, update and notification preferences. Accounts, vehicles, history and permission to send remote commands are left out. **Reset Preferences** restores the defaults and keeps accounts and history.

## Your data

Vehicle history is stored in a database on your Mac, and credentials in the macOS Keychain. [Data retention](data-retention.md) lists how long each kind is kept.

### Export and share

| Export | Format | Where |
|---|---|---|
| Charging sessions, trips and monthly mileage | CSV, or an XLSX workbook | **Log**, export menu |
| Business mileage log | CSV | **Log**, export menu |
| Trips with recorded positions | GPX | **Log**, export menu |
| Full history | JSON | **Log**, export menu |
| Vehicle report | Text, or PDF through the share sheet | **Car**, report menu |
| Handover pack for a sale | A folder with a summary, CSV files without locations, and a checklist | **Car → Export Handover Pack…** |
| Whole database | SQLite | **Settings → Privacy & Data** |

The handover pack leaves out the VIN and registration unless you include them. With Screenshot Privacy Mode on, reports mask the VIN and omit the registration and parking location.

### Back up automatically

Choose a folder under **Settings → Privacy & Data → Automatic Backup**. Hisingen copies the database there each week, and keeps the last four copies and one a month for a year. Backups contain vehicle identifiers and saved places and are not encrypted. Erasing history does not remove them.

### Erase

**Erase This Vehicle's Local Data** removes one car's history, snapshots and artwork, and keeps your sign-in. **Erase All Local Vehicle Data** also removes saved vehicle and home charging credentials.

If the Keychain blocks a deletion, the vehicle data has already gone. Allow access and repeat **Erase All Local Vehicle Data** before you reconnect.

### Sign out

- **One of several cars:** signing out removes the active car from the garage and the account stays signed in. Use **Bring Back** under **Settings → Accounts → Garage & Fleet** to return it. A home charger paired to the car is unpaired.
- **The whole account:** choose **Sign Out Entire Account…**, or sign out the last car. Hisingen removes the account's credentials and stays signed out after a restart.

Local history is kept after you sign out unless you turn on **Erase local history on sign out** in **Privacy & Data**.

## Trips and charges in Spotlight

This is off until you turn on **Find trips and charges in Spotlight** under **Settings → Privacy**. Each entry holds a date, a distance or energy figure and the car's nickname, never a place, note or VIN. Trips you marked Private are left out unless you also turn on **Include private trips**. Removing a record, signing a car out or turning the setting off removes it from search. The newest 500 trips and 500 charges of each car are listed.

## Privacy

There is no Hisingen account, vehicle-data server, analytics or advertising. Your Mac connects directly to the services your features use.

| Service | What it receives | Default |
|---|---|---|
| Polestar or Volvo | Your sign-in, vehicle requests and commands | When you connect a car |
| Apple | The car's coordinates, to look up the address | On; turn off **Vehicle Location** |
| Open-Meteo | The car's coordinates, rounded to two decimals | On; turn off **Vehicle Weather** |
| GitHub | A request for the update feed | On; turn off update checks |
| Charger, meter and price services | See [Home charging](home-charging.md#privacy-and-data) | Only after you set one up |
| ntfy | The text of each alert | Only after you set it up |

Precise location history is off by default. **Screenshot Privacy Mode** in **Settings → Privacy & Data** hides the VIN, registration, coordinates and addresses so you can share a screenshot. It does not change text in the menu bar.

For the full policy, see [Privacy](../PRIVACY.md).
