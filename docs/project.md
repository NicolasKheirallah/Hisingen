# About Hisingen

## History

Hisingen began with a small frustration: I was at my Mac, wanted to check something on the car, and had to go and find my phone.

The name comes from an island in Gothenburg, the city where both Volvo and Polestar have their roots.

[Nicolas Kheirallah](https://github.com/NicolasKheirallah) maintains the project. Thank you to everyone who tests it on cars and configurations I don't have.

## Credits

- [Polaris](https://github.com/simonbusborg/polaris) by Simon Busborg. Early Polestar code came from Polaris through an AI coding assistant, and the small protobuf helper set is still identical to it. Thank you to Simon for raising it in [issue 33](https://github.com/NicolasKheirallah/Hisingen/issues/33).
- [pypolestar](https://github.com/pypolestar/pypolestar) and [polestar_api](https://github.com/pypolestar/polestar_api/) by Tuen Lee and contributors, whose work on the Polestar services made much of this possible.
- [unofficial-polestar-api](https://github.com/kildahldev/unofficial-polestar-api), an independent client. Hisingen checked gRPC field meanings against it and uses the same app-version values.
- [Sparkle](https://github.com/sparkle-project/Sparkle) for signed updates.
- [Open-Meteo](https://open-meteo.com/) for weather data (CC BY 4.0).
- [Elpriset just nu.se](https://www.elprisetjustnu.se/) for Swedish spot prices.

Copyright notices and licence texts are in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md), which also ships inside the app.

## Direction

Testing on real cars decides most priorities. See the [open issues](https://github.com/NicolasKheirallah/Hisingen/issues), or [propose a feature](https://github.com/NicolasKheirallah/Hisingen/issues/new?template=feature_request.md).

Hisingen is a desktop app. The macOS version is the main one, and a [Windows version](../Windows/README.md) is in development. The project will not:

- run a cloud service or require an account
- include analytics or advertising
- offer live tracking
- ship an iOS or Android app
- show controls that a car cannot perform
