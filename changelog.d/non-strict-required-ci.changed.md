- **Pull requests no longer restart green CI whenever `main` advances.** Branch protection still
  requires `ci-required` and conflict-free merging, while the merged `main` commit receives the
  complete CI and release-validation run.
