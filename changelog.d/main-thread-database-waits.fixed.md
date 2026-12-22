- **Hisingen could stop responding while the database was busy.** Saving a charging baseline or a
  command receipt waited for backups and compaction to finish. These writes now run in the
  background. Databases over 128 MB are checked for damage after launch, so they open faster.
