# Yan-K Avatar Toolbox

[English](README.md) | [繁體中文](README.zh-TW.md) | 日本語 | [한국어](README.ko.md)

VRChat アバター制作のための Unity エディターツール集です。

| ツール | できること |
|---|---|
| [Pose Editor](#pose-editor) | アバターにポーズを付けてクリップとして保存（2.0 の新ツール） |
| [Material Converter](#material-converter) | マテリアルを別のシェーダー用に変換 |
| [Physics Converter](#physics-converter) | PhysBone や Dynamic Bone などの揺れもの設定とコンストレイントを別のシステムに変換（2.0 の新ツール） |
| [Blendshape Editor](#blendshape-editor) | ブレンドシェイプの編集、読み込み、書き出し |
| [Material Editor](#material-editor) | オブジェクトのマテリアルとテクスチャを一括管理 |
| [Scene Controller](#scene-controller) | プレビュー用のアバター、カメラ、ライトの設定 |
| [Smart Package](#smart-package) | `.unitypackage` ファイルのエクスポートとインポート |

> [!NOTE]
> NonToon Converter は 2.0 で [Material Converter](#material-converter) になりました。lilToon から NonToon への変換だけでなく、さまざまなシェーダーの間でどの方向にも変換できます。

## インストール

Unity 2022.3 以降に対応しています。VRChat SDK は必要ありません。

- VCC / ALCOM：[Explosive Theorem Lab. の VPM リスト](https://xtlcdn.github.io/vpm/)を追加し、プロジェクトに Yan-K Avatar Toolbox を追加します
- Booth：[Booth の商品ページ](https://yan-k.booth.pm/items/8191277)から入手できます
- GitHub：[Releases](https://github.com/Yan-K/AvatarToolbox/releases) から `.unitypackage` をダウンロードし、Unity にインポートします
- Package Manager：`Edit` > `Project Settings` > `Package Manager` を開き、次の内容で Scoped Registry を追加してから、Package Manager の `My Registries` で Yan-K Avatar Toolbox をインストールします

  ```text
  Name: Yan-K
  URL: https://registry.npmjs.org
  Scope: com.yank
  ```

- Git：[Git](https://git-scm.com/) をインストールしたうえで、Unity の Package Manager で `+` > `Install package from git URL…`（Unity 2022.3 では `Add package from git URL…`）を選び、次の URL を貼り付けます

  ```text
  https://github.com/Yan-K/AvatarToolbox.git?path=/Packages/com.yank.avatartoolbox
  ```

すべてのツールは `Tools/Yan-K` メニューにあります。表示言語は English、简体中文、繁體中文、日本語、한국어 の 5 つです。

## Pose Editor

シーンビューでヒューマノイドのアバターにポーズを付け、静止したアニメーションクリップとして保存します。2.0 の新ツールです。

<img src="docs/images/pose-editor.png" width="640" alt="Pose Editor のウィンドウ">

- 1 人でも複数のキャラクターでも、IK、FK、またはその両方でポーズを付けられます。手足はその場にも、ほかのキャラクターにも固定できます
- 体、手、顔のページに分かれていて、人型や手の図から関節を選べます
- 髪、スカート、しっぽも動かせます。近くのチェーンを追従させることもできます
- ポーズの左右反転や、クリップ、ほかのキャラクター、コピーしたポーズからの部分的なミックスができます
- Animation ウィンドウや Timeline で開いたクリップに、フレームごとにポーズを付けられます。「自動キー」は変更した部位に、「キーを追加」はポーズ全体にキーを打ちます
- ポーズの全体または一部を保存できます。「シーンに適用」でシーンのアバターに反映したり、Idle Master（待機モーションを作る別のツール）へ直接送ったりもできます

## Material Converter

マテリアルを別のシェーダー用に変換します。どの方向にも変換できます。NonToon Converter に代わるツールです。

<img src="docs/images/material-converter.png" width="640" alt="Material Converter のウィンドウ">

- マテリアル、オブジェクト、Prefab、フォルダー、シーン、プロジェクト全体を追加できます。シェーダーが欠落したマテリアルも対象です
- 「コピー」は新しいマテリアルを作ります。「上書き」は元のマテリアルを変更し、「履歴」に復元用のバックアップを残します（初期設定でオン）
- 「精密」は元の見た目に近づけます。「テクスチャのみ」はテクスチャだけを割り当てます
- 失われる項目、近似になる項目、合わなくなるアニメーションをマテリアルごとに表示します
- 「すべてのシェーダー…」では、ほかのどのシェーダーも選べます。プロパティは名前で対応付けられ、テクスチャの割り当て先は自分で選べます

| 種類 | 対応シェーダー |
|---|---|
| トゥーン | lilToon とそのバリアント、Poiyomi、NonToon、NiloToon、PotaToon、MToon、VRChat Toon、UnityChanToonShader、Unity Toon Shader |
| 一般 | Built-in Standard、URP Lit、HDRP Lit、Unlit、Graphlit、Filamented、Mochie |

## Physics Converter

PhysBone、Dynamic Bone、SpringBone などの揺れもの設定と、コンストレイント（Constraint）を別のシステムに変換します。どの方向にも変換できます。2.0 の新ツールです。

<img src="docs/images/physics-converter.png" width="640" alt="Physics Converter のウィンドウ">

- 失われるもの、近似になるもの、機能しなくなるアニメーションを変換前に確認できます。変換後にはレポートが出ます
- 元のコンポーネントは「無効にして残す」（初期設定）、「複製」、「削除」から選べます
- Prefab ファイルは必ず新しいファイルに変換され、元のファイルは変わりません
- コライダーも一緒に変換します
- 「精密フィット」は、Dynamic Bone との変換と MagicaCloth2 への変換で、チェーンをシミュレーションして合う値を探します（初期設定でオン）
- MagicaCloth2、Dynamic Bone、VRM 0.x への変換では、複数のチェーンを 1 つのコンポーネントにまとめられます。「同じ設定を統合」は揺れ方が変わらないものをまとめ、リストで複数の行を選んで「統合」を押すこともできます

| 種類 | 対応システム |
|---|---|
| 物理 | PhysBone、Dynamic Bone、SpringBone (VRM 1.0)、SpringBone (VRM 0.x)、MagicaCloth2、ImitatedPhysics、JigglePhysics、YASP |
| コンストレイント | Unity Constraints、VRChat Constraints、ImitatedPhysics Constraints、YASP Constraints |

## Blendshape Editor

たくさんのブレンドシェイプをまとめて編集し、アニメーションクリップとして書き出しや読み込みができます。

<img src="docs/images/blendshape-editor.png" width="420" alt="Blendshape Editor のウィンドウ">

- `===Eye===` のような区切り行は自動でグループになります。名前での検索もできます
- 1 本のスライダーで、選択中のブレンドシェイプをまとめて動かせます。1 回のドラッグは 1 回の「元に戻す」で戻ります
- `.anim` への書き出しは、すべて、非ゼロのみ、変更のみ、カスタムから選べます
- 読み込む前にプレビューできます。アバターにない名前は「再マッピング」で、手動または自動で対応付けられます
- Animation ウィンドウや Timeline の記録中は、変更がキーとして記録されます

## Material Editor

オブジェクトが使っているすべてのマテリアルとテクスチャを確認し、変更できます。

<img src="docs/images/material-editor.png" width="420" alt="Material Editor のウィンドウ">

- 「マテリアルモード」と「テクスチャモード」で、ルートオブジェクト以下で使われているものを一覧表示します。マテリアル 1 つだけでも使えます
- マテリアルは名前かシェーダー、テクスチャは名前かプロパティで検索できます
- チェックした行をまとめてクローン、置換、リセットできます。実行前に件数を表示して確認します
- 「確認」を使うと、選んだマテリアルのテクスチャだけを表示します
- 変更した行には印が付きます。未保存の編集があるまま閉じると、保存するか元に戻すかを確認します

## Scene Controller

プレビュー用に、アバター、カメラ、ライト、ポストプロセスを設定します。

<img src="docs/images/scene-controller.png" width="420" alt="Scene Controller のウィンドウ">

- 「オービット」と「フリーフライ」のカメラを、プレイモード中にマウスと WASD/QE で操作できます
- 自分のカメラをシーンに保存できます。カメラはアバターに追従します
- スカイボックス、フォグ、床を変更し、ディレクショナルライト、回転する 5 灯のポイントライト、リフレクションプローブで照らせます
- ポストプロセスのプロファイルを切り替えられます。Unity の Post Processing パッケージがない場合は、ウィンドウのボタンからインストールできます
- アバターはスライダーで動かすか、「自動移動」に任せられます

## Smart Package

`.unitypackage` ファイルをエクスポート、インポートします。競合はインポート前に確認できます。

<img src="docs/images/smart-package.png" width="640" alt="Smart Package のウィンドウ">

- アセットを、依存するファイルと一緒にエクスポートできます。不足しているファイルの数も表示します
- Packages 内のパッケージもエクスポートでき、インポート先のプロジェクトの Packages に入ります
- 「構造を維持」、「自動整理」、「単一フォルダー」でエクスポート後の場所を決め、結果をツリーで確認できます
- 検索、並べ替え、種類での絞り込みのほか、拡張子や名前（正規表現）での除外もできます
- 複数のパッケージを一度にインポートでき、ファイル単位で選べます
- ファイルごとに新規、同一、更新、GUID 競合、パス競合、インポート不可を表示します。競合したときの動作は、上書き、スキップ、確認から選べます

## 更新履歴、ライセンス、クレジット

- [更新履歴](CHANGELOG.md)
- [MIT ライセンス](LICENSE)
- 制作：[Yan-K](https://github.com/Yan-K)
- VPM リスト：Vistanz（[@JLChnToZ](https://github.com/JLChnToZ)）
