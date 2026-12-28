# Yan-K Avatar Toolbox

[English](README.md) | 繁體中文 | [日本語](README.ja.md) | [한국어](README.ko.md)

製作 VRChat Avatar 用的 Unity 編輯器工具。

| 工具 | 用途 |
|---|---|
| [Pose Editor](#pose-editor) | 幫 Avatar 擺姿勢，並存成動畫（2.0 新增） |
| [Material Converter](#material-converter) | 把材質換成另一種著色器 |
| [Physics Converter](#physics-converter) | 在不同系統之間轉換骨骼物理和約束（2.0 新增） |
| [Blendshape Editor](#blendshape-editor) | 編輯、匯入和匯出 BlendShape |
| [Material Editor](#material-editor) | 批次管理物件的材質和貼圖 |
| [Scene Controller](#scene-controller) | 設定預覽用的 Avatar、相機和燈光 |
| [Smart Package](#smart-package) | 匯出和匯入 `.unitypackage` 檔案 |

> [!NOTE]
> NonToon Converter 在 2.0 已更新成 [Material Converter](#material-converter)。現在可以在多種著色器之間互相轉換，不再只能從 lilToon 轉成 NonToon。

## 安裝

支援 Unity 2022.3 以上的版本，不需要 VRChat SDK。

- VCC / ALCOM：加入 [Explosive Theorem Lab. 的 VPM 清單](https://xtlcdn.github.io/vpm/)，再把 Yan-K Avatar Toolbox 加到專案
- Booth：從 [Booth 頁面](https://yan-k.booth.pm/items/8191277)取得
- GitHub：從 [Releases](https://github.com/Yan-K/AvatarToolbox/releases) 下載 `.unitypackage`，再匯入 Unity
- Package Manager：開啟 `Edit` > `Project Settings` > `Package Manager`，用下面的內容新增一個 Scoped Registry，再到 Package Manager 的 `My Registries` 安裝 Yan-K Avatar Toolbox

  ```text
  Name: Yan-K
  URL: https://registry.npmjs.org
  Scope: com.yank
  ```

- Git：先安裝 [Git](https://git-scm.com/)，在 Unity 的 Package Manager 選 `+` > `Install package from git URL…`（Unity 2022.3 是 `Add package from git URL…`），貼上：

  ```text
  https://github.com/Yan-K/AvatarToolbox.git?path=/Packages/com.yank.avatartoolbox
  ```

所有工具都在 `Tools/Yan-K` 選單裡。介面語言有 English、简体中文、繁體中文、日本語和 한국어。

## Pose Editor

在 Scene 視窗幫人形 Avatar 擺姿勢，每個姿勢存成一個靜態動畫。2.0 新增。

<img src="docs/images/pose-editor.png" width="640" alt="Pose Editor 視窗">

- 可以同時擺一個或多個角色，用 IK、FK 或兩者並用；手腳可以固定在原位，也可以固定到另一個角色身上
- 身體、手部和臉部各有一頁，直接在畫好的人形和手上點選關節
- 頭髮、裙子和尾巴也能擺，附近的骨鏈可以跟著動
- 可以左右鏡像，也可以混合其他動畫、其他角色或複製的姿勢中的部位
- 在 Animation 視窗或 Timeline 開啟動畫，就能逐格擺姿勢：「自動 Key」寫入改過的部位，「加 Key」寫入整個姿勢
- 可以儲存整個姿勢或只存一部分，用「套用到場景」套到場景中的 Avatar，或直接傳送到 Idle Master（另一個製作待機動畫的工具）

## Material Converter

把材質從一種著色器轉換成另一種，任何方向都可以。取代原本的 NonToon Converter。

<img src="docs/images/material-converter.png" width="640" alt="Material Converter 視窗">

- 可以加入材質、物件、Prefab、資料夾、場景或整個專案，著色器遺失的材質也包含在內
- 「副本」會建立新的材質；「取代」會直接修改原本的材質，並在「歷史記錄」保留備份供還原（預設開啟）
- 「精確」會盡量接近原本的外觀；「僅貼圖」只對應貼圖
- 每個材質都會列出遺失和近似的項目，以及不再對應的動畫
- 「所有著色器…」可以選擇其他任何著色器：依屬性名稱對應，貼圖要放到哪裡由你選擇

| 類型 | 支援的著色器 |
|---|---|
| 卡通 | lilToon 和它的變體、Poiyomi、NonToon、NiloToon、PotaToon、MToon、VRChat Toon、UnityChanToonShader、Unity Toon Shader |
| 一般 | Built-in Standard、URP Lit、HDRP Lit、Unlit、Graphlit、Filamented、Mochie |

## Physics Converter

把骨骼物理和約束從一種系統轉換成另一種，任何方向都可以。2.0 新增。

<img src="docs/images/physics-converter.png" width="640" alt="Physics Converter 視窗">

- 轉換前就會列出失去和近似的項目，以及會失效的動畫；轉換後有報告
- 原本的元件可以選擇「停用並保留」（預設）、「複製」或「刪除」
- Prefab 檔案一律轉換成新檔案，原本的檔案不會改變
- 碰撞體也會一起轉換
- 轉成或轉出 Dynamic Bone、轉成 MagicaCloth2 時，「精確擬合」會模擬骨骼鏈來找出對應的數值（預設開啟）
- 轉成 MagicaCloth2、Dynamic Bone、VRM 0.x 時，可以把多條鏈合成一個元件：「合併相同設定」會合併擺動不變的鏈，也可以在清單選取多列後按「合併」

| 類型 | 支援的系統 |
|---|---|
| 物理 | PhysBone、Dynamic Bone、SpringBone (VRM 1.0)、SpringBone (VRM 0.x)、MagicaCloth2、ImitatedPhysics、JigglePhysics、YASP |
| 約束 | Unity Constraints、VRChat Constraints、ImitatedPhysics Constraints、YASP Constraints |

## Blendshape Editor

一次編輯多個 BlendShape，並以動畫檔匯出或匯入。

<img src="docs/images/blendshape-editor.png" width="420" alt="Blendshape Editor 視窗">

- `===Eye===` 這類分隔列會自動變成群組，也可以用名稱搜尋
- 用一條滑桿設定所有勾選的 BlendShape，拖曳一次只算一個復原步驟
- 匯出成 `.anim`：全部、僅非零值、僅已修改或自訂
- 匯入前可以先預覽；這個 Avatar 沒有的名稱可以用「重新對應」手動指定或自動配對
- Animation 視窗或 Timeline 錄製時，修改會記錄成關鍵影格

## Material Editor

查看和更換物件使用的所有材質和貼圖。

<img src="docs/images/material-editor.png" width="420" alt="Material Editor 視窗">

- 「材質模式」和「貼圖模式」會列出根物件底下用到的所有項目，也可以只放一個材質
- 材質可以用名稱或著色器搜尋，貼圖可以用名稱或屬性搜尋
- 一次複製、替換或還原所有勾選的列，執行前會先確認並顯示數量
- 「檢視」只列出所選材質的貼圖
- 改過的列會有標記，關閉時如果有未儲存的編輯，會詢問要儲存還是還原

## Scene Controller

設定預覽用的 Avatar、相機、燈光和後處理。

<img src="docs/images/scene-controller.png" width="420" alt="Scene Controller 視窗">

- 「軌道」和「自由飛行」相機，在播放模式中用滑鼠和 WASD/QE 操作
- 可以在場景中儲存自己的相機，相機會跟著 Avatar
- 可以更換天空盒、霧和地板，並使用方向光、五個旋轉點光源和反射探針打光
- 可以切換後處理設定檔；專案沒有 Unity 的 Post Processing 套件時，視窗裡有安裝按鈕
- 用滑桿移動 Avatar，或用「自動移動」讓它自己動

## Smart Package

匯出和匯入 `.unitypackage` 檔案，匯入前就能看到衝突。

<img src="docs/images/smart-package.png" width="640" alt="Smart Package 視窗">

- 匯出資產時一併包含相依的檔案，並顯示遺失的數量
- 也能匯出 Packages 裡的套件，匯入後會放進對方專案的 Packages
- 用「保留結構」、「自動整理」或「單一資料夾」決定檔案匯出後的位置，檔案樹會顯示結果
- 可以搜尋、排序和篩選類型，也可以依副檔名或名稱（Regex）排除檔案
- 可以同時匯入多個套件，並從中挑選單一檔案
- 每個檔案都會標示新增、相同、更新、GUID 衝突、路徑已占用或無法匯入；發生衝突時可以選擇覆蓋、略過或詢問

## 更新記錄、授權和製作

- [更新記錄](CHANGELOG.md)
- [MIT 授權](LICENSE)
- 製作：[Yan-K](https://github.com/Yan-K)
- VPM 清單：Vistanz（[@JLChnToZ](https://github.com/JLChnToZ)）
