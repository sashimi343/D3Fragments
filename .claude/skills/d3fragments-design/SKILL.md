---
name: d3fragments-design
description: >
  D3Fragments のライブラリ機能（`src/` の公開 API、利用者から見た動作、アナライザの規則など）を追加・変更する際の設計方針の検討手順と、参考にする OSS の一覧。
  機能の追加・変更の方針を立てるとき、Issue の提案を取り込むべきか判断するとき、API の形を決めるときに使う。
---

# D3Fragments の設計方針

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

## 参考にする OSS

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
