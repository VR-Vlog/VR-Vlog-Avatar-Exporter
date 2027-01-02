# Batch metadata

`VRVlog.LilToonExporter.BatchExport.Run` reads the UTF-8 JSON file passed with
`-vrvlogBatchExport`. Use a disposable project copy for batch work. Version 1
continues to accept the original name and author options.

For version 2, send `inspectMetadata: true` and the job keys, asset paths and
scene file IDs. Each successful job returns a `metadata` event with the saved
name, author and license options, followed by a `finished` event for the run.
This operation does not convert the avatar. `consentText` is the Japanese
source string for the local-use consent prompt, and `consentVersion` is its revision.

To export, send a new version 2 request with the reviewed `name`, `author` and
`license` per job. Set `acceptedLocalTerms: true` and include the displayed
`consentVersion` only after the user accepts. The metadata event does not
provide `acceptedLocalTerms`. An unsupported revision, missing confirmation,
or invalid metadata fails that job without writing a VRM. The author and
license entered for this export are not saved back to the project.
