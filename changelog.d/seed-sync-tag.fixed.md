- **The release workflow named the appcast seed branch after `main`.** The `seed-sync` job
  overrode `TAG` with `github.ref_name`, which is the branch on a manual dispatch, so the seed PR was
  titled and branched for `main` instead of the release. The job now inherits `inputs.tag`, and a
  release-pipeline test guards it.
