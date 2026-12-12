# Search recovery regression

Run both modes from the repository root. They share an output assembly, so rebuild when switching modes. Using `--no-build` can silently run the wrong suite.

```powershell
$project = 'tests/BiliCopilot.UI.Tests/BiliCopilot.UI.Tests.csproj'
dotnet test $project -c Release
dotnet test $project -c Release -p:SearchRecoveryRegression=true --filter FullyQualifiedName~SearchRecoveryInvestigationTests
```

The default mode runs the navigation tests with a stub search page. Recovery mode links the real page, excludes `NavigationFrameTests` and `NavigationViewModelTests`, and exercises retries, stale responses, close/reopen, paging and lazy PGC loading. `SearchRecoveryInvestigation=true` remains an alias.

The suite uses controlled service responses. It checks the XAML refresh binding in source. Input events, runtime bindings, authentication and live/user/article sections require separate checks.

## Trace a submission

Follow the random ID in `SearchSubmission <Guid> <stage>` from `submitted` through `command`, `navigation` and `page`. Match it to `Search <PageId> <QueryId> submission <Guid>` for request outcomes. AV/BV links may open playback without a search request. `empty` and `region` take separate paths.

[Investigation and validation history](https://github.com/MangMax/Bili.Copilot/issues/125)
