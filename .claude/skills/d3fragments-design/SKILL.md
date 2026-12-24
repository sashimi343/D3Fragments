---
name: d3fragments-design
description: >
  D3Fragments のライブラリ機能（`src/` の公開 API、利用者から見た動作、アナライザの規則など）を追加・変更する際の設計方針の検討手順と、参考にする OSS の一覧。
  機能の追加・変更の方針を立てるとき、Issue の提案を取り込むべきか判断するとき、API の形を決めるときに使う。
---

# D3Fragments の設計方針

## 設計思想

D3Fragments の設計思想（目指しているもの）は以下のとおりである。

- **ドメインモデル貧血症を防ぐ**: Handler の責務は「集約の取得」「集約・値オブジェクト・ドメインルールの呼び出し」「外部とのオーケストレーション」に限る。状態の判定と変更は集約へ、値の検証は値オブジェクトへ置く方が自然に書ける部品を提供する。
- **書き方で迷わせない**: AI エージェントや初見の開発者でも同じ設計を再現できるように、推奨する書き方に自然と誘導されるような（他の書き方がしづらいような）クラス・インターフェース構成とし、外れたコードはコンパイルエラーやアナライザ警告などで静的に検出する。
- **横断的関心事は Pipeline に置く**: 変更の保存とトランザクションは Pipeline Behavior が行い、Handler・Repository は保存しない。ドメインイベントは Commit の前後で配信する。
- **集約の境界を型で守る**: Repository は集約ルートだけに作れる。削除は `DeletionToken` を経由する。汎用的な CRUD は公開しない。
- **アプリの選択を奪わない**: DBMS・認証方式・ログイン手順などはライブラリを利用する各アプリが選ぶ。ライブラリが提供するのは、それらを D3Fragments のアーキテクチャに合わせるための部品だけ。
- **必要になってから作る**: 実際に必要性が確認できた機能だけを追加する。

## 方針検討の流れ

Issue の「要件」と「対応方針（案）」は決定事項ではなく、候補の1つとして扱う。

ライブラリの機能を追加・変更する場合は、以下の順に検討する。公開 API や利用者から見た動作が変わらない修正（内部の不具合修正、テスト、CI など）では、実装例の調査は省略してよい。

1. **課題を確かめる**
   - 解決策を除き、「誰が、どの場面で、何に困っているか」を書き直す。要件に API の名前や形が含まれる場合は、達成したい結果に言い換える。
   - 根拠となる事実（利用アプリのコード、不具合、計測結果など）を示す。Issue に書かれていること、AI の推測、他の OSS にあることは、必要性の根拠にしない。
   - 現在の回避策と、対応しない場合の影響を書く。
   - 「進める」「保留（再開の条件を付ける）」「見送る」のいずれかを推奨する。根拠を確認できなければ「進める」を推奨しない。
   - 「進める」以外の場合は、ここでユーザに判断を仰ぐ。
2. **既存の機能を俯瞰する**
   - 目的、利用場面、拡張する箇所が近い公開 API・アナライザ規則・未着手の Issue を挙げる。
   - 今回の機能を加えた後に、利用者が似た手段の使い分けで迷わないかを確認する。
3. **実装例を調べる**
   - 対象は、同様の機能を提供する OSS ライブラリ・フレームワークと、DDD やクリーンアーキテクチャに基づく ASP.NET Core アプリケーション（サンプルアプリやテンプレートを含む）とする。
   - まず後述の「参考にする OSS」から、検討する機能に関係するものだけを確認する。全部を確認する必要はない。該当するものがない場合や、比較に足りない場合だけ、ほかの OSS を検索する。
   - 記憶に頼らず、実際のソースコードや公式ドキュメントを確認する。
   - API の形だけでなく、その設計にした理由、制約、利用者が困っている点（Issue や Discussion など）も確認する。
   - 見つからなかった場合は、その旨を方針案に書く。
4. **実現手段を比較する**
   - 次の案を検討し、成り立たない案は理由を1行で書く。
     - ドキュメントや既存機能の組み合わせで対応する
     - 既存の API を拡張する
     - 既存の API を統合・置換・削除する（破壊的変更を含む）
     - 新しい API を追加する
   - 差分の小ささではなく、変更後の API 全体の分かりやすさで比べる。
   - 新しい API を追加する場合は、既存の API と統合しない理由を書く。
5. **方針を決める**
   - 「設計思想」に照らして判断する。反する点や両立しない点は明記し、ユーザの判断を仰ぐ。
   - 他の OSS で採用されていることだけを理由に採用しない。
   - 方針案には、参考にした実装例の URL、取り入れる点、取り入れない点とその理由を書く。
   - 参考にするのは考え方や API の設計までとし、ソースコードは転記しない。

## 破壊的変更の扱い（1.0 未満）

- 破壊的変更であることだけを理由に、案を見送らない。
- 採用するのは、利用者の書き方が統一される、誤用を防げるなど、利用者への効果を説明できる場合に限る。内部の整理だけを理由にしない。
- 置き換えた古い API は原則として同じ変更で削除し、新旧を併存させない。
- 影響を受ける API と、変更前後の書き換え例を方針案に書く。
- 再設計が Issue の範囲を超える場合は、範囲を広げるか、先に別の Issue で行うかをユーザに確認する。
- ponytail の「最短の差分」は、決定した設計を実装するときに適用し、設計案の選択には適用しない。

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
