---
name: issue-driven-development
description: >
  GitHub Issues に登録されたイシューをもとに機能開発・不具合修正等の開発作業を実施する際の作業手順をまとめたスキル。
  Issue の内容からの要件定義・完了条件の設定、開発作業の実施、レビュー・承認依頼、マージ後の後片付けまでの一連の流れについて説明する。
  ユーザから「Issue #xxx の開発を行って」「#xx に対応して」「#xx の改修方針を立てて」「#xx の内容を確認して、取り込むべきか判断して」など、
  Issue 番号を含む開発・調査・方針検討の依頼があった場合にこのスキルを適用する。
---

# D3Fragments の Issue 駆動開発

このセクションでは、D3Fragments における Issue 駆動開発の手順について説明する。ユーザからの Issue 番号を含む開発依頼を受けた場合に、どのように要件定義、開発作業、レビュー・承認依頼を行うかを具体的に示す。

調査や方針検討だけを依頼された場合は、手順3の承認依頼まで行い、承認を得てから手順4以降に進む。

## 手順

1. **Issueの確認**:
   - ユーザから依頼された番号の Issue の内容（コメントを含む）を確認し、目的や背景、要求事項を把握する。
2. **影響調査、実現方針検討**:
   - Issue の内容を実現するための方針や影響範囲を調査する。
   - ライブラリの機能（`src/` の公開 API やアナライザの規則など）を追加・変更する場合は、後述の「ライブラリ機能の設計方針」に従って方針を検討する。
   - 方針が未検証の前提（外部ライブラリの挙動など）に依存する場合は、方針を確定する前に PoC で実現可能か確かめる。PoC のコードはリポジトリに入れず、scratchpad に置く。
   - Issue の内容から判断できない事項や不明点は、ユーザに確認する。
3. **対応方針の確定**:
   - 手順2で検討した方針が Issue の内容と乖離していないか確認する。
   - 破壊的変更にあたるかどうかを確認し、あたる場合は利用者への影響を方針に含める。
   - ユーザに対応方針および完了条件を確認し、承認を得る。
   - 承認後、以下を1つのコメントにまとめて Issue に投稿し、後から追跡できるようにする。検討途中の案は投稿しない。
     - 採用した方針とその理由（ユーザに確認した内容、AI 自身が判断した事項を含む）
     - 見送った案とその理由
     - 参考にした実装例の URL（ある場合）
     - 完了条件
4. **実装・検証**:
   - 実装を始める前に、最新の `main` ブランチから案件用のブランチ（`feature/<issue番号>-<内容の簡単な説明>`、不具合修正は `fix/<issue番号>-<内容の簡単な説明>`）を作成する。別の案件のブランチの上で作業を始めない。
   - 同じフォルダで別のセッションが作業している場合は、git worktree を作成し、そこで作業する。
   - 決定した方針に従って実装を行う。方針を変える必要が生じた場合は、ユーザに確認する。
   - 実装は `/ponytail:ponytail` スキルの手順・原則に従い、必要最小限の変更にとどめる。ただし、`AGENTS.md` やこのスキルの決まりと食い違う場合は、`AGENTS.md` とこのスキルを優先する。特に以下は省略しない。
     - 対応方針の承認（手順3）
     - CI のテスト品質の基準を満たすテスト
     - 英語・日本語の XML コメント、リソース、ドキュメント
   - `src/` の機能を追加・変更・削除した場合は、`/documenting` スキルに従って `docs/` への影響を確認し、影響があれば同じ変更で更新する。
   - Issue の範囲外の問題を見つけた場合は、勝手に直さずユーザに報告し、別 Issue にすることを提案する。
   - 実装後、定義した完了条件に基づいて動作検証を行い、ユーザの要求を満たしていることを確認する。
     - `src/` や `tests/` を変更した場合は、テストと `dotnet tool exec Sashimi343.Obrussa@1.* -- check` を実行する。ミューテーションテストは CI で実行されるため、ローカルでは必要な場合だけ実行する。
     - アナライザや CI のチェックを追加・変更した場合は、わざと違反させ、警告や失敗になることも確かめる。確認用の変更は必ず元に戻す。
     - アナライザを変更した場合は、ローカルで作ったパッケージを使ってデモアプリもビルドする（手順は `dev-docs/for_library_maintainer.md` の「未公開の変更をデモアプリで確かめる」を参照）。
5. **レビュー・承認依頼**:
   - 実装内容、検証結果、確認できていない事項をユーザに報告し、コミット・push・Pull Request 作成をまとめて行ってよいか1回で確認する。
   - 承認後、`<リポジトリルート>/.github/pull_request_template.md` のフォーマットに従って Pull Request を作成し、ユーザにレビュー・承認を依頼する。
     - 関連Issueに `Close #<issue番号>` を記載する。
     - 確認できていない事項は「テスト観点・方法」に記載する。
     - 破壊的変更の場合は、コミットメッセージと Pull Request のタイトルの先頭に `[Breaking]` を付ける（暫定運用）。
6. **Pull Request 作成後の対応**:
   - CI が失敗した場合は、原因を調べて修正する。
   - レビューコメント（Copilot によるものを含む）は、指摘が妥当か確かめてから対応する。妥当なら修正し、対応内容をスレッドに返信する。妥当でないと判断した場合は、修正せずにその理由をユーザに報告する。
   - 修正によって Pull Request の本文と実際の変更内容が合わなくなった場合は、本文も更新する。
7. **後片付け**:
   - Pull Request が**マージされた**ことを確認した後、以下の作業を行う。
     - 最新の `main` ブランチを取得する。
     - worktree を使用した場合は、未コミットの変更が無いことを確認して削除する。
     - ローカルの案件用ブランチを削除する（リモートのブランチはマージ時に自動で削除される）。

## ライブラリ機能の設計方針

ライブラリの機能を追加・変更する場合は、以下の順に検討する。公開 API や利用者から見た動作が変わらない修正（内部の不具合修正、テスト、CI など）では、実装例の調査は省略してよい。

1. **`AGENTS.md` の「設計思想」を判断基準にする**:
   - 機能を取り込むかどうか、どのような API にするかは、設計思想に照らして判断する。
   - 設計思想に反する点や、設計思想どうしが両立しない点がある場合は、方針案に明記してユーザの判断を仰ぐ。
2. **同様の機能の実装例を調べる**:
   - 対象は、同様の機能を提供する OSS ライブラリ・フレームワークと、DDD やクリーンアーキテクチャに基づく ASP.NET Core アプリケーション（サンプルアプリやテンプレートを含む）とする。
   - まず後述の「参考にする OSS」から、検討する機能に関係するものだけを確認する。全部を確認する必要はない。該当するものがない場合や、比較に足りない場合だけ、ほかの OSS を検索する。
   - 記憶に頼らず、実際のソースコードや公式ドキュメントを確認する。
   - API の形だけでなく、その設計にした理由、制約、利用者が困っている点（Issue や Discussion など）も確認する。
   - 見つからなかった場合は、その旨を方針案に書く。
3. **実装例と比較して方針を決める**:
   - 実装例は参考であり、判断基準は `AGENTS.md` の設計思想とする。他で採用されていることだけを理由に採用しない。
   - 方針案には、参考にした実装例の URL、取り入れる点、取り入れない点とその理由を書く。
   - 参考にするのは考え方や API の設計までとし、ソースコードは転記しない。

### 参考にする OSS

| 種類 | OSS | 参考になる機能 | D3Fragments と比較するときの注意点 |
|---|---|---|---|
| アプリ | [dotnet/eShop](https://github.com/dotnet/eShop) | 集約・値オブジェクト（[Ordering.Domain](https://github.com/dotnet/eShop/tree/main/src/Ordering.Domain)）、トランザクションの Pipeline Behavior（[Behaviors](https://github.com/dotnet/eShop/tree/main/src/Ordering.API/Application/Behaviors)）、ドメインイベントの配信（[Ordering.Infrastructure](https://github.com/dotnet/eShop/tree/main/src/Ordering.Infrastructure)） | Handler が `SaveEntitiesAsync` を呼んで保存する |
| アプリ | [kgrzybek/modular-monolith-with-ddd](https://github.com/kgrzybek/modular-monolith-with-ddd) | エンティティ・ドメインルール・Unit of Work（[BuildingBlocks](https://github.com/kgrzybek/modular-monolith-with-ddd/tree/master/src/BuildingBlocks)）、設計判断の理由（[ADR](https://github.com/kgrzybek/modular-monolith-with-ddd/tree/master/docs/architecture-decision-log)） | 保存は Pipeline ではなく Handler のデコレーターで行う。2024年6月から更新がないため、API の新しさは参考にしない |
| テンプレート | [ardalis/CleanArchitecture](https://github.com/ardalis/CleanArchitecture) | 層の分け方、検証を置く場所、Unit of Work（[設計の説明](https://github.com/ardalis/CleanArchitecture/tree/main/docs/content)） | 汎用リポジトリの書き込みメソッドが、呼び出しごとに保存する |
| フレームワーク | [abpframework/abp](https://github.com/abpframework/abp) | DDD の部品全般（[ドキュメント](https://github.com/abpframework/abp/tree/dev/docs/en/framework/architecture/domain-driven-design)）、ASP.NET Core Identity との連携（[modules/identity](https://github.com/abpframework/abp/tree/dev/modules/identity/src)） | 汎用的な CRUD リポジトリを提供する。アプリ全体の構成まで決めるフレームワークで、対象範囲が広い |
| ライブラリ | [martinothamar/Mediator](https://github.com/martinothamar/Mediator) | Command / Query の実行、Pipeline、通知の API（[src/Mediator](https://github.com/martinothamar/Mediator/tree/main/src/Mediator)） | Source Generator で実装している |
| ライブラリ | [SteveDunn/Vogen](https://github.com/SteveDunn/Vogen) | 値オブジェクト、EF Core との連携（[ドキュメント](https://github.com/SteveDunn/Vogen/blob/main/docs/site/Writerside/topics/reference/EfCoreIntegrationHowTo.md)）、誤用を検出するアナライザ（[Rules](https://github.com/SteveDunn/Vogen/tree/main/src/Vogen/Rules)） | 値オブジェクトを基底クラスではなく Source Generator で作る |
| ライブラリ | [ardalis/SmartEnum](https://github.com/ardalis/SmartEnum) | 型安全な列挙型、JSON・EF Core の変換（[src](https://github.com/ardalis/SmartEnum/tree/main/src)） | 連携先ごとにパッケージを分けている |
| ライブラリ | [ardalis/Result](https://github.com/ardalis/Result) | `Result` とエラーの種類、HTTP 応答への変換（[Ardalis.Result.AspNetCore](https://github.com/ardalis/Result/tree/main/src/Ardalis.Result.AspNetCore)） | HTTP 応答への変換を、属性や規約でも行える |

- [MediatR](https://github.com/LuckyPennySoftware/MediatR) のソースコードは参照しない。ライセンスが RPL-1.5 と商用ライセンスのデュアルライセンスで、コードへのアクセス自体を条件への同意とみなすと定めているため。Pipeline などの設計は martinothamar/Mediator を参考にする。
- リンク切れ、アーカイブ、ライセンスの変更に気付いた場合は、ユーザに報告し、この表の更新を提案する。

## 関連スキル

- `/analyzer-rule`: D3Fragments の独自アナライザールール (`DFRxxxx`) の実装時の手順やルールを定義する
- `/xml-commenting`: public / protected なメンバに対する XML コメントの記述方法（多言語対応）やルールを定義する
- `/obrussa`（`obrussa` プラグイン）: テスト品質の計測と、足りないテストを追加する手順をまとめている
- `/documenting`: 利用者向け公開ドキュメント（`docs/`）の作成・更新時の手順やルールを定義する
- `/ponytail:ponytail`: 過剰な実装を避け、必要最小限のコードで実現するための手順・原則を定義する（外部プラグイン。`.claude/settings.json` で依存プラグインとして定義している）
