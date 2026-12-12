<#
.SYNOPSIS
    CI で実行するジョブを、変更されたファイルから決める。
.DESCRIPTION
    変更されたファイルのパス（リポジトリルートからの相対パス）をパイプラインで受け取り、次を出力する。
      build    : ビルド・ドキュメント・パッケージ作成が必要か
      test     : テストとテスト品質（カバレッジ・静的チェック）の検査が必要か
      mutation : ミューテーションテストを行うパッケージ名（JSON 配列。matrix に渡す）
      workflows: ワークフローの静的チェック（actionlint）が必要か
    GITHUB_OUTPUT があればそこに書き、無ければ標準出力に表示する。
    分類できないファイルは「すべて必要」とみなす（新しいディレクトリが検査から漏れないように）。
.EXAMPLE
    git diff --name-only main | ./scripts/CiPlan.ps1
#>
param(
    [Parameter(ValueFromPipeline)] [string[]] $Path,
    # すべてのジョブとパッケージを対象にする（workflow_dispatch）
    [switch] $All,
    # ミューテーションテストを行わない（リリース用の Pull Request。バージョン番号だけの変更のため）
    [switch] $SkipMutation
)

begin { $files = [System.Collections.Generic.List[string]]::new() }
process { foreach ($p in $Path) { if ($p) { $files.Add($p.Replace('\', '/')) } } }
end {
    # ミューテーションテストの対象: src のプロジェクト（obrussa.json の ignoreProjects を除く）。
    # テストディレクトリや閾値は obrussa.json にあり、Obrussa の action が読む
    $ignored = @((Get-Content (Join-Path $PSScriptRoot '../obrussa.json') -Raw | ConvertFrom-Json).ignoreProjects)
    $packages = @(Get-ChildItem (Join-Path $PSScriptRoot '../src') -Recurse -Filter *.csproj | ForEach-Object BaseName |
        Where-Object { $_ -notin $ignored } | Sort-Object)

    # ビルドもテストも不要なファイル
    $noBuild = '^(demo/|dev-docs/|\.claude/|\.github/(?!workflows/ci\.yml$)|README(\.ja)?\.md$|AGENTS\.md$|LICENSE$|\.gitignore$|gitignore\.d/)'
    # ビルド（ドキュメント・パッケージ作成）だけが必要なファイル
    $buildOnly = '^(docs/|docfx/|assets/|scripts/(BuildDocs|GenerateToc)\.ps1$|scripts/Release\.cs$)'

    $build = $All.IsPresent
    $test = $All.IsPresent
    # ワークフローと actionlint の設定
    $workflows = $All.IsPresent -or [bool]($files -match '^\.github/(workflows/|actionlint\.ya?ml$)')
    $targets = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($file in $files) {
        if ($file -match $noBuild) { continue }
        $build = $true
        if ($file -match $buildOnly) { continue }
        $test = $true

        $names = switch -Regex ($file) {
            '^src/Analyzers/D3Fragments\.Analyzers\.Package/' { @(); break }
            '^src/Analyzers/(D3Fragments\.Analyzers(\.CodeFixes)?)/' { $Matches[1]; break }
            '^tests/D3Fragments\.Analyzers\.Tests/' { 'D3Fragments.Analyzers', 'D3Fragments.Analyzers.CodeFixes'; break }
            '^tests/D3Fragments\.Identity\.EFCore\.Tests/' { 'D3Fragments.Identity.EFCore', 'D3Fragments.AspNetCore'; break }
            '^src/([^/]+)/' { $Matches[1]; break }
            '^tests/([^/]+)\.Tests/' { $Matches[1]; break }
            # 共通の設定・スクリプト・ワークフローなど
            default { $packages }
        }
        foreach ($name in $names) {
            # src/ 直下の共通ファイル（Directory.Build.props など）はパッケージ名に一致しないため、すべてを対象にする
            if ($name -in $packages) { [void]$targets.Add($name) } else { $packages | ForEach-Object { [void]$targets.Add($_) } }
        }
    }
    if ($All) { $packages | ForEach-Object { [void]$targets.Add($_) } }
    if ($SkipMutation -or -not $test) { $targets.Clear() }

    $mutation = ConvertTo-Json -Compress -InputObject @($packages | Where-Object { $targets.Contains($_) })
    $lines = @("build=$($build.ToString().ToLowerInvariant())", "test=$($test.ToString().ToLowerInvariant())", "mutation=$mutation", "workflows=$($workflows.ToString().ToLowerInvariant())")
    if ($env:GITHUB_OUTPUT) { $lines | Add-Content -Path $env:GITHUB_OUTPUT -Encoding utf8 }
    $lines | Write-Output
}
