# Agent notes

## Save model

- The save model is currently **v1** (`SaveManager.CurrentSaveVersion = 1`).
- Do **not** iterate or bump the save model version. There are no migration layers for older saves; only the current v1 shape is supported.
- Do not add legacy compatibility paths, old field aliases, historical revision matching, or save migration helpers. If the save shape changes before release, update the v1 DTOs and tests directly.
- Only cover the current v1 save model in tests: reject unknown versions, and keep v1 round-trip behavior intact.
