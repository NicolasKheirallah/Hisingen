- **Windows ownership figures now have a shared input contract for the Period Report.** A new
  `VehicleOwnership` domain file validates a purchase price, purchase date and annual decline,
  reuses the existing depreciation calculator, and applies the resulting figures and basis line to
  a report input so the Log report can consume them without a second assumption model.
