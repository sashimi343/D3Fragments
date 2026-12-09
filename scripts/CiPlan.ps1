<#
.SYNOPSIS
    CI で実行するジョブを、変更されたファイルから決める。
.DESCRIPTION
    変更されたファイルのパス（リポジトリルートからの相対パス）をパイプラインで受け取り、次を出力する。
      build    : ビルド・ドキュメント・パッケージ作成が必要か
      test     : テストとテスト品質（カバレッジ・静的チェック）の検査が必要か
      mutation : ミューテーションテストを行うパッケージ（JSON 配列。matrix に渡す）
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
    # name: src のプロジェクト名, testDir: Stryker を実行するテストプロジェクト,
    # testProjects: 追加で指定するテストプロジェクト（testDir からの相対パス）, threshold: ミューテーションスコアの閾値
    $packages = @(
        @{ name = 'D3Fragments'; testDir = 'D3Fragments.Tests' }
        @{ name = 'D3Fragments.Application'; testDir = 'D3Fragments.Application.Tests' }
        # Identity 用の拡張メソッドのテストは D3Fragments.Identity.EFCore.Tests にある
        @{ name = 'D3Fragments.AspNetCore'; testDir = 'D3Fragments.AspNetCore.Tests'; testProjects = @('D3Fragments.AspNetCore.Tests.csproj', '../D3Fragments.Identity.EFCore.Tests/D3Fragments.Identity.EFCore.Tests.csproj') }
        @{ name = 'D3Fragments.AspNetCore.OpenApi'; testDir = 'D3Fragments.AspNetCore.OpenApi.Tests' }
        @{ name = 'D3Fragments.EFCore'; testDir = 'D3Fragments.EFCore.Tests' }
        @{ name = 'D3Fragments.Identity.EFCore'; testDir = 'D3Fragments.Identity.EFCore.Tests' }
        @{ name = 'D3Fragments.Testing'; testDir = 'D3Fragments.Testing.Tests' }
        @{ name = 'D3Fragments.Testing.EFCore'; testDir = 'D3Fragments.Testing.EFCore.Tests' }
        @{ name = 'D3Fragments.Analyzers'; testDir = 'D3Fragments.Analyzers.Tests' }
        # 到達しないコードがあるため基準未満を許容する
        @{ name = 'D3Fragments.Analyzers.CodeFixes'; testDir = 'D3Fragments.Analyzers.Tests'; threshold = 60 }
    ) | ForEach-Object { [pscustomobject]@{ name = $_.name; testDir = $_.testDir; testProjects = @($_.testProjects ?? @()); threshold = $_.threshold ?? 70 } }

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
            default { $packages.name }
        }
        foreach ($name in $names) {
            # src/ 直下の共通ファイル（Directory.Build.props など）はパッケージ名に一致しないため、すべてを対象にする
            if ($name -in $packages.name) { [void]$targets.Add($name) } else { $packages.name | ForEach-Object { [void]$targets.Add($_) } }
        }
    }
    if ($All) { $packages.name | ForEach-Object { [void]$targets.Add($_) } }
    if ($SkipMutation -or -not $test) { $targets.Clear() }

    $mutation = ConvertTo-Json -Compress -Depth 3 -InputObject @($packages | Where-Object { $targets.Contains($_.name) })
    $lines = @("build=$($build.ToString().ToLowerInvariant())", "test=$($test.ToString().ToLowerInvariant())", "mutation=$mutation", "workflows=$($workflows.ToString().ToLowerInvariant())")
    if ($env:GITHUB_OUTPUT) { $lines | Add-Content -Path $env:GITHUB_OUTPUT -Encoding utf8 }
    $lines | Write-Output
}
