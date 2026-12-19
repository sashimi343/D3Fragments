# ライブラリメンテナー向け情報

## パッケージ作成

```
dotnet pack D3Fragments.slnx -c Release -o artifacts
```

- ビルド時に `scripts/SeparateDocs.ps1` が XML ドキュメントを en(既定) / ja に分離する（要 PowerShell 7 `pwsh`）
- ローカル版を区別する場合は `--version-suffix local.1` などを付与

## 未公開の変更をデモアプリで確かめる

デモアプリ（`demo/`）は NuGet のパッケージを参照するため、未公開の変更はローカルで作ったパッケージで確かめる。

1. `dotnet pack D3Fragments.slnx -c Release -o artifacts --version-suffix local.1` でパッケージを作る（バージョンは `<VersionPrefix>-local.1`）
2. デモアプリのフォルダに、`artifacts/` を参照する `nuget.config` を置く

   ```xml
   <?xml version="1.0" encoding="utf-8"?>
   <configuration>
     <!-- 未公開の D3Fragments をリポジトリで作ったパッケージから参照する。公開後は削除する -->
     <packageSources>
       <add key="D3Fragments-local" value="../../artifacts" />
     </packageSources>
   </configuration>
   ```

3. デモアプリの `Directory.Packages.props` の D3Fragments のバージョンを、作ったパッケージのバージョンにする

- 同じバージョンのパッケージは NuGet のキャッシュ（`~/.nuget/packages`）から使われるため、作り直すたびに `local.2`、`local.3` と番号を上げる
- `nuget.config` は正式版のリリースの前に削除する（残っているとリリース用の Pull Request の CI が失敗する）。D3Fragments の参照は準備ワークフローが新しいバージョンにする

## リリース

`Directory.Build.props` の `VersionPrefix`（プレリリースは `VersionSuffix` も）がバージョンの正本。タグはリリースの公開時にワークフローが作る。

1. Actions の **Prepare release** を `main` で実行し、バージョンを入力する（`0.5.0`、プレリリースは `0.5.0-preview.1` など）。
   `prepare-release.yml` が次を行う
   - `release/v<バージョン>` ブランチを作り、`scripts/Release.cs prepare` でファイルを更新する
     - `VersionPrefix` / `VersionSuffix` の更新
     - 正式版のみ: `AnalyzerReleases.Unshipped.md` の規則を `AnalyzerReleases.Shipped.md` の `## Release <バージョン>` に移す（規則が無ければ何もしない）、
       デモアプリ（`demo/*/Directory.Packages.props`）の D3Fragments の参照を新しいバージョンにする
   - GitHub Release の下書きを `--generate-notes` で作る（正式版は直前の正式版からの変更、プレリリースは prerelease として）
   - Pull Request を作る
2. Pull Request の CI で `scripts/Release.cs check --pr` がリリースできる状態か検査する
   - バージョンが SemVer で、既存のどの `v*` タグより大きく、タグも nuget.org のパッケージもまだ無い
   - アナライザの全規則に `docs/{en,ja}/analyzers/<ID>.md` がある
   - 正式版のみ: Unshipped に規則が残っていない、デモアプリの参照がバージョンと一致し `nuget.config` が無い
3. ドキュメント（`docs/`）が新しい機能に追いついているか確認し、下書きのリリースノートを編集して、Pull Request をマージする
4. `main` への push で `release.yml` が動く。`v<バージョン>` のタグが既にあれば何もしない。無ければ
   - 検査（`Release.cs check`）と下書きの存在確認
   - build / test / docs / pack / NuGet への push（environment `nuget`）
   - 下書きのリリースを、公開したコミットを対象に公開する（このときタグが作られる）
   - 正式版のみ: ドキュメントサイトを GitHub Pages に公開する

- プレリリースでは、アナライザの規則は Unshipped に残し、デモアプリは最新の正式版を参照したままにし、ドキュメントサイトも公開しない
- `release.yml` が失敗したらタグは作られないので、失敗したジョブを再実行する（NuGet への push は `--skip-duplicate`）。
  コードの修正が必要なら `main` に Pull Request を出してマージすれば、同じバージョンで再度実行される
- 準備ワークフローを実行した後に `main` にマージした Pull Request は下書きのリリースノートに含まれないため、必要なら手で追記する
- 旧系列の修正版（`0.5.0-preview.1` の後の `0.4.1` など）は、既存のどのタグより大きいという検査で拒否される。保守ブランチが必要になったら検査を見直す
- デモアプリは公開されたパッケージで復元・ビルドできることを手で確認する（NuGet への反映には少し時間がかかる）

### リポジトリの設定

- **GitHub App**: 準備ワークフローが作る Pull Request で CI を動かすため、GITHUB_TOKEN ではなく App のトークンを使う
  （GITHUB_TOKEN による push や Pull Request の作成ではワークフローが起動しない）
  - Repository permissions は Contents: Read and write、Pull requests: Read and write。このリポジトリにだけインストールする
  - Actions の Variables に `RELEASE_APP_CLIENT_ID`（App の Client ID）、Secrets に `RELEASE_APP_PRIVATE_KEY`（秘密鍵）を登録する
- **Ruleset**
  - `main`: Pull Request と CI の `build` を必須にする。App のトークンで作った Pull Request でも CI は動くため、変更は不要
  - `v*` タグ: 作成・更新・削除を禁止し、Bypass list に Admin ロールと上記の App を入れる。
    `release.yml` の finalize ジョブが App のトークンで下書きのリリースを公開し、そのときにタグが作られるため
- **environment `nuget`**: デプロイを `main` ブランチに限定する。NuGet の Trusted Publishing のポリシーはワークフローのファイル名 `release.yml` と environment 名に結び付いているため、変更しない
- **environment `github-pages`**: デプロイを `main` ブランチから許可する

## ドキュメントサイト

`docs/<lang>` の Markdown と、XML ドキュメントコメントから生成した API リファレンスを DocFX で言語別にビルドする。
このフォルダ（`dev-docs/`）はリポジトリ内でのみ参照する文書の置き場で、サイトには含めない。

```pwsh
dotnet build D3Fragments.slnx -c Release
dotnet tool restore
./scripts/BuildDocs.ps1
dotnet docfx serve _site   # http://localhost:8080
```

- `scripts/BuildDocs.ps1` は言語ごとに dll と分割済み XML をステージングして DocFX を実行し、`_site/<lang>` を生成する
- `docs/<lang>/toc.yml`（ナビバー）は手書き。各セクション（`guide/` など）の `toc.yml` は `scripts/GenerateToc.ps1` がファイル名順に自動生成する（`index.md` が先頭）
- 生成物（`_site/`、`docs/*/api/`、`docs/*/*/toc.yml`）はコミットしない
- 公開は `release.yml`（正式版のリリース時）で NuGet パッケージと同時に行う。PR の CI でもビルドだけ行い、リンク切れを検出する
- GitHub Pages の公開元は Settings → Pages → Source を **GitHub Actions** にしておく

## テスト品質の確認

テスト品質の計測には [Obrussa](https://github.com/sashimi343/Obrussa) を使う。Pull Request の CI（`ci.yml`）で検査し、基準を満たさなければ失敗する。
ローカルでも以下の手順で同じ計測ができる。coverage・reportgenerator・Stryker は `dotnet tool restore` で入る。

| 指標 | 基準（パッケージごと） | `D3Fragments.Analyzers.CodeFixes` |
|---|---|---|
| 分岐カバレッジ（`obrussa coverage`） | 80% 以上 | 70% 以上 |
| ミューテーションスコア（`obrussa mutation`） | 70% 以上 | 60% 以上 |
| 静的チェック（`obrussa check`） | 指摘 0 件 | 同じ |

- 閾値と例外はルートの `obrussa.json` にある。`D3Fragments.Analyzers.CodeFixes` は到達しないコード（防御的な分岐）があるため基準を下げている
- AI エージェントでの計測・改善には、`obrussa` プラグインのスキルを使う（`.claude/settings.json` で有効にしている）

### Obrussa のバージョン

- CI は Obrussa の action をメジャータグ `@v1` で参照する。Obrussa の minor / patch のリリースは、D3Fragments を変更しなくても自動で反映される
- Obrussa ではチェックの追加が minor 扱いのため、Obrussa のリリースを境に、D3Fragments 側の変更と関係なく CI が失敗することがある。
  CI が急に失敗したら、まず [Obrussa のリリース](https://github.com/sashimi343/Obrussa/releases) を確認する
- ローカルでは `dotnet tool exec Sashimi343.Obrussa@1.* -- <コマンド>` で、CI と同じメジャーバージョンを使う（ツールマニフェストには入れない）
- Obrussa のメジャーバージョンが上がったら、`ci.yml` のタグと、このドキュメント・`AGENTS.md`・スキルの `@1.*` をそろえて更新する

### CI での実行

`scripts/CiPlan.ps1` が変更されたファイルから実行するジョブを決める。

- `demo/`、`dev-docs/`、`.github/`（`ci.yml` 以外）、README などだけの変更: ビルドもテストも行わない
- `docs/`、`docfx/`、`assets/` などだけの変更: ビルド（ドキュメント・パッケージ作成）だけを行う
- それ以外: ビルドに加えて、カバレッジを取りながらのテストと静的チェック（`test-quality`）を行い、
  変更されたパッケージのミューテーションテスト（`mutation`）を行う。共通の設定（`Directory.Build.props` など）やワークフローの変更では全パッケージが対象
- テストは `net10.0` と `net11.0` の両方を対象にする（`src/` は `net10.0` だけ。`net11.0` は .NET 11 のアプリから使われたときの互換性の確認）。
  `test-quality` は TFM ごとの matrix で並行して実行し、カバレッジと静的チェックは `net10.0` だけで行う。
  ミューテーションテストも `net10.0` だけで行う（環境変数 `TestTargetFramework=net10.0` でテストを `net10.0` だけでビルドする）
- `release/` ブランチ（リリース用の Pull Request）ではミューテーションテストを行わない
- `.github/workflows/` か `.github/actionlint.yaml` の変更があれば、ワークフローを actionlint で検査する（`actionlint`）。
  `bash` のステップは shellcheck でも検査されるが、`pwsh` のステップの中身は検査されない。
  actionlint が内蔵するアクションの定義が古いことによる誤検知は `.github/actionlint.yaml` で除外している（actionlint の更新時に見直す）
- Ruleset の必須チェックは、すべてのジョブの結果をまとめる `check-success` だけにする
- テストのログ、カバレッジ、静的チェック、ミューテーションテストの結果は、ワークフローの artifact（`test-quality`、`mutation-<パッケージ名>`）と Job Summary で確認できる

ミューテーションテストの生存が誤検知（下記の Stryker が有効化できない変異）で基準を下回ったときは、
手で変異を入れてテストが失敗することを確かめ、`// Stryker disable once <mutator> : <理由>` で除外する。

### カバレッジ

```bash
dotnet build D3Fragments.slnx -c Debug
dotnet dotnet-coverage collect "dotnet test D3Fragments.slnx -c Debug --no-build --framework net10.0" -f cobertura -o TestResults/coverage.cobertura.xml
dotnet reportgenerator -reports:TestResults/coverage.cobertura.xml -targetdir:TestResults/coverage -reporttypes:"TextSummary;JsonSummary;Html" -assemblyfilters:"+D3Fragments*;-*.Tests" -classfilters:"-System.*;-Microsoft.*"
```

- テストランナーが MTP のため、`coverlet.collector`（`--collect`）は使えない
- CI と同じく `net10.0` だけで計測する。`net11.0` のテストは `dotnet test D3Fragments.slnx --framework net11.0` で実行する
- `-classfilters` でソースジェネレータの生成コード（Regex、OpenAPI）を除外する

```bash
dotnet tool exec Sashimi343.Obrussa@1.* -- coverage TestResults/coverage/Summary.json
```

### 静的チェック

```bash
dotnet tool exec Sashimi343.Obrussa@1.* -- check
```

アサーションのないテスト、Skip、Sleep、テストのない public 型・診断 ID などを検出する。指摘があれば終了コード 1。
誤検知は抑制コメントか `obrussa.json` の `disabledChecks` で除外できる（Obrussa の README を参照）。

### ミューテーションテスト

設定はルートの `stryker-config.json`。対象の src プロジェクトをテストするテストプロジェクトのディレクトリ（`tests/<パッケージ名>.Tests`。違う場合は `obrussa.json` の `testDir`）で、パッケージごとに実行する。
テストプロジェクトは複数の TFM を対象にしており、そのままでは Stryker が解析できないため、`TestTargetFramework` で1つに絞る
（Stryker の `--target-framework` は netstandard2.0 のアナライザーまでその TFM でコンパイルしようとして失敗するため使わない）。

```bash
export TestTargetFramework=net10.0
cd tests/D3Fragments.EFCore.Tests
dotnet dotnet-stryker -f ../../stryker-config.json --project D3Fragments.EFCore.csproj
cd ../..
dotnet tool exec Sashimi343.Obrussa@1.* -- mutation tests/D3Fragments.EFCore.Tests/StrykerOutput
```

- Windows では Stryker が Visual Studio の MSBuild でプロジェクトを解析するため、`global.json` の SDK が要求するバージョン以上の MSBuild を含む Visual Studio が必要（要求バージョンは SDK フォルダの `minimumMSBuildVersion` に書かれている。11.0.1xx では 18.11）
- Stryker は bin を書き換えるため、実行後に通常のテストを行う前にビルドし直す
- 複数のテストプロジェクトを指定するとき、未ビルドの状態だと Stryker の解析が時々失敗し、そのテストプロジェクトが黙って除外される。
  先に各テストプロジェクトを `dotnet build` しておく（CI も同じ）
- レポートは各テストプロジェクトの `StrykerOutput/`（コミットしない）。`obrussa mutation` はその中のレポートを集計する
- `obrussa mutation` は `ConfigureAwait(false → true)` の等価ミュータントと static 初期化子の中の変異を除いたスコアを出す。
  Stryker の `ignore-methods` は待機している呼び出しの中の変異（`SaveChangesAsync` の削除など）まで除外するため使わない
- 次の変異は Stryker が有効化できず、誤って「生存」になる。手で変異を入れてテストが失敗するか確かめる
  - static 初期化子の中（集計結果に `(static)` と表示され、スコアの計算から除く）や、static 初期化から呼ばれる処理（`TypeSafeEnum` の登録など。スコアに含まれる）
  - EF Core のモデル構築（規約、`OnModelCreating`、`ConfigureConventions`）。モデルがプロセス内でキャッシュされるため
  - アナライザーの `RegisterCompilationStartAction` の中（規則の登録を行うかどうかの早期リターンなど）
- `D3Fragments.AspNetCore` の Identity 用の拡張メソッド（`D3Fragments.AspNetCore.Identity`）のテストは、記録用の認証サービスで標準の `SignInManager` と比べるため `D3Fragments.Identity.EFCore.Tests` にある。
  `D3Fragments.AspNetCore` は両方のテストプロジェクトを指定して実行する（CI では `obrussa.json` の `testProjects`）

  ```bash
  cd tests/D3Fragments.AspNetCore.Tests
  dotnet dotnet-stryker -f ../../stryker-config.json --project D3Fragments.AspNetCore.csproj --test-project D3Fragments.AspNetCore.Tests.csproj --test-project ../D3Fragments.Identity.EFCore.Tests/D3Fragments.Identity.EFCore.Tests.csproj
  ```

- Testcontainers を使う `D3Fragments.Testing.EFCore.Tests` は Docker が必要

### フレーキーなテストの検出

Release ビルド後に `dotnet test D3Fragments.slnx -c Release --no-build` を 10 回実行し、1 回でも結果が変わったテストを報告する。
