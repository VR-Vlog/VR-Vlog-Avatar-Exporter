# Batch export with reviewed metadata

`VRVlog.LilToonExporter.BatchExport.Run` reads the UTF-8 JSON file passed with
`-vrvlogBatchExport`. Use a disposable project copy for batch work. Version 1
continues to accept the original name and author options.

Version 2 exports what the user reviewed before the run. Send the `name`,
`author` and `license` options per job. Set `acceptedLocalTerms: true` and
include the displayed `consentVersion` only after the user accepts the local-use
terms. `BatchExport.LocalConsentText` is the Japanese source string of that
prompt and `BatchExport.LocalConsentVersion` is its revision. An unsupported
revision, missing confirmation, or invalid metadata fails that job without
writing a VRM. The author and license entered for this export are not saved back
to the project.
