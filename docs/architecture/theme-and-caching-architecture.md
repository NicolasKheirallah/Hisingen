# Themes and image caching

## Themes

A theme is a colour palette. Spacing, corner radius, type and borders are the same in every theme. Hisingen has nine built-in themes, and users can create their own.

Each car can have its own theme. If it has none, the default for its brand is used. `PreferencesStore` resolves the theme and `syncAppThemeStorageKey()` writes the result to the `app_theme` key when the car or brand changes. SwiftUI views observe that key and update.

Custom themes are stored in the database through `CustomThemeStore`. The colour rules are in [DESIGN.md](../../DESIGN.md).

## Vehicle images

| Store | Content | Limit |
|---|---|---|
| `CarImageCache`, memory | Downloaded image data | 32 MB, least recently used removed first |
| `CarImageCache`, SQLite table `vehicle_images` | The same data, kept across restarts | One entry per car and angle |
| `VehicleArtworkStore` | Decoded images ready to draw | 8 images |

A lookup checks memory, then the database, then the provider. Downloads larger than 5 MB are rejected. Database writes run on a serial queue.

When the user erases local data, the cache starts a new epoch. A download that began earlier cannot then put an erased image back.

[Persistence](persistence.md) covers the database, and [Data flow](data-flow.md#merging) covers how readings are cached and merged.
