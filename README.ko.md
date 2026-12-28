# Yan-K Avatar Toolbox

[English](README.md) | [繁體中文](README.zh-TW.md) | [日本語](README.ja.md) | 한국어

VRChat 아바타 제작을 위한 Unity 에디터 도구 모음입니다.

| 도구 | 하는 일 |
|---|---|
| [Pose Editor](#pose-editor) | 아바타의 포즈를 잡아 클립으로 저장 (2.0 신규) |
| [Material Converter](#material-converter) | 머티리얼을 다른 셰이더로 변환 |
| [Physics Converter](#physics-converter) | PhysBone, Dynamic Bone 등의 물리 설정과 제약 조건을 다른 시스템으로 변환 (2.0 신규) |
| [Blendshape Editor](#blendshape-editor) | 블렌드쉐이프 편집, 가져오기, 내보내기 |
| [Material Editor](#material-editor) | 오브젝트의 머티리얼과 텍스처를 일괄 관리 |
| [Scene Controller](#scene-controller) | 미리보기용 아바타, 카메라, 조명 설정 |
| [Smart Package](#smart-package) | `.unitypackage` 파일 내보내기와 가져오기 |

> [!NOTE]
> NonToon Converter는 2.0에서 [Material Converter](#material-converter)로 바뀌었습니다. 이제 lilToon에서 NonToon으로만이 아니라 여러 셰이더 사이에서 어느 방향으로든 변환할 수 있습니다.

## 설치

Unity 2022.3 이상을 지원합니다. VRChat SDK는 필요하지 않습니다.

- VCC / ALCOM: [Explosive Theorem Lab.의 VPM 목록](https://xtlcdn.github.io/vpm/)을 추가한 다음 프로젝트에 Yan-K Avatar Toolbox를 추가합니다
- Booth: [Booth 페이지](https://yan-k.booth.pm/items/8191277)에서 받을 수 있습니다
- GitHub: [Releases](https://github.com/Yan-K/AvatarToolbox/releases)에서 `.unitypackage`를 내려받아 Unity로 가져옵니다
- Package Manager: `Edit` > `Project Settings` > `Package Manager`를 열고 다음 내용으로 Scoped Registry를 추가한 다음, Package Manager의 `My Registries`에서 Yan-K Avatar Toolbox를 설치합니다

  ```text
  Name: Yan-K
  URL: https://registry.npmjs.org
  Scope: com.yank
  ```

- Git: [Git](https://git-scm.com/)을 설치한 다음, Unity의 Package Manager에서 `+` > `Install package from git URL…`(Unity 2022.3에서는 `Add package from git URL…`)을 선택하고 다음 주소를 붙여 넣습니다

  ```text
  https://github.com/Yan-K/AvatarToolbox.git?path=/Packages/com.yank.avatartoolbox
  ```

모든 도구는 `Tools/Yan-K` 메뉴에 있습니다. 표시 언어는 English, 简体中文, 繁體中文, 日本語, 한국어입니다.

## Pose Editor

씬 뷰에서 휴머노이드 아바타의 포즈를 잡고, 각 포즈를 정지된 애니메이션 클립으로 저장합니다. 2.0에 새로 추가되었습니다.

<img src="docs/images/pose-editor.png" width="640" alt="Pose Editor 창">

- 한 명 또는 여러 캐릭터의 포즈를 IK, FK 또는 둘 다 사용해 잡을 수 있습니다. 손과 발은 제자리에 고정하거나 다른 캐릭터에 고정할 수 있습니다
- 신체, 손, 얼굴 페이지가 나뉘어 있으며, 그려진 인체와 손에서 관절을 선택합니다
- 머리카락, 치마, 꼬리도 움직일 수 있고, 가까운 체인이 따라오게 할 수 있습니다
- 포즈를 좌우 반전하거나, 클립, 다른 캐릭터, 복사한 포즈에서 일부만 믹스할 수 있습니다
- Animation 창이나 Timeline에서 연 클립의 포즈를 프레임마다 잡을 수 있습니다. '자동 키'는 바꾼 부위에, '키 추가'는 포즈 전체에 키를 추가합니다
- 포즈 전체 또는 일부를 저장하거나, '씬에 적용'으로 씬의 아바타에 적용하거나, Idle Master(대기 애니메이션을 만드는 별도의 도구)로 바로 보낼 수 있습니다

## Material Converter

머티리얼을 다른 셰이더로 변환합니다. 어느 방향으로든 변환할 수 있습니다. NonToon Converter를 대체합니다.

<img src="docs/images/material-converter.png" width="640" alt="Material Converter 창">

- 머티리얼, 오브젝트, 프리팹, 폴더, 씬 또는 프로젝트 전체를 추가할 수 있습니다. 셰이더가 없는 머티리얼도 포함됩니다
- '복사본'은 새 머티리얼을 만듭니다. '덮어쓰기'는 원본 머티리얼을 변경하고, 복원할 수 있도록 '기록'에 백업을 보관합니다(기본으로 켜짐)
- '정확하게'는 원본 외형에 가깝게 변환하고, '텍스처만'은 텍스처만 옮깁니다
- 손실되거나 근사로 바뀌는 항목과 더 이상 맞지 않는 애니메이션을 머티리얼마다 표시합니다
- '모든 셰이더…'에서는 다른 어떤 셰이더든 고를 수 있습니다. 속성은 이름으로 연결되고, 텍스처를 넣을 곳은 직접 고릅니다

| 종류 | 지원하는 셰이더 |
|---|---|
| 툰 | lilToon과 그 배리언트, Poiyomi, NonToon, NiloToon, PotaToon, MToon, VRChat Toon, UnityChanToonShader, Unity Toon Shader |
| 일반 | Built-in Standard, URP Lit, HDRP Lit, Unlit, Graphlit, Filamented, Mochie |

## Physics Converter

피직스본(PhysBone), 다이나믹 본(Dynamic Bone) 등의 물리 설정과 제약 조건(Constraint)을 다른 시스템으로 변환합니다. 어느 방향으로든 변환할 수 있습니다. 2.0에 새로 추가되었습니다.

<img src="docs/images/physics-converter.png" width="640" alt="Physics Converter 창">

- 손실되는 것, 근사로 바뀌는 것, 작동하지 않게 되는 애니메이션을 변환 전에 확인할 수 있고, 변환 후에는 보고서가 나옵니다
- 원본 컴포넌트는 '비활성화하여 유지'(기본값), '복제', '삭제' 중에서 고릅니다
- 프리팹 파일은 항상 새 파일로 변환되며 원본 파일은 바뀌지 않습니다
- 콜라이더도 함께 변환합니다
- '정밀 맞춤'은 Dynamic Bone과의 양방향 변환과 MagicaCloth2로의 변환에서 체인을 시뮬레이션해 맞는 값을 찾습니다(기본으로 켜짐)
- MagicaCloth2, Dynamic Bone, VRM 0.x로 변환할 때 여러 체인을 컴포넌트 하나로 합칠 수 있습니다. '같은 설정 합치기'는 똑같이 흔들리는 체인을 합치고, 목록에서 여러 행을 선택해 '합치기'를 눌러도 됩니다

| 종류 | 지원하는 시스템 |
|---|---|
| 물리 | PhysBone, Dynamic Bone, SpringBone (VRM 1.0), SpringBone (VRM 0.x), MagicaCloth2, ImitatedPhysics, JigglePhysics, YASP |
| 제약 조건 | Unity Constraints, VRChat Constraints, ImitatedPhysics Constraints, YASP Constraints |

## Blendshape Editor

여러 블렌드쉐이프를 한 번에 편집하고, 애니메이션 클립으로 내보내거나 가져옵니다.

<img src="docs/images/blendshape-editor.png" width="420" alt="Blendshape Editor 창">

- `===Eye===` 같은 구분 행은 자동으로 그룹이 되며, 이름으로 검색할 수도 있습니다
- 슬라이더 하나로 선택한 블렌드쉐이프를 모두 조절합니다. 한 번 드래그한 것은 실행 취소 한 번으로 되돌아갑니다
- `.anim` 파일로 내보낼 때 모두, 0이 아닌 것만, 변경된 항목만, 사용자 지정 중에서 고릅니다
- 가져오기 전에 미리 볼 수 있습니다. 아바타에 없는 이름은 '재매핑'에서 직접 또는 자동으로 연결합니다
- Animation 창이나 Timeline에서 녹화 중이면 변경 사항이 키로 기록됩니다

## Material Editor

오브젝트가 사용하는 모든 머티리얼과 텍스처를 확인하고 변경합니다.

<img src="docs/images/material-editor.png" width="420" alt="Material Editor 창">

- '머티리얼 모드'와 '텍스처 모드'는 루트 오브젝트 아래에서 사용하는 모든 항목을 표시합니다. 머티리얼 하나만 넣어도 됩니다
- 머티리얼은 이름이나 셰이더로, 텍스처는 이름이나 속성으로 검색합니다
- 체크한 행을 한꺼번에 복제, 교체, 초기화할 수 있으며, 실행하기 전에 개수를 보여 주고 확인합니다
- '확인'을 사용하면 선택한 머티리얼의 텍스처만 표시합니다
- 변경한 행에는 표시가 붙고, 저장하지 않은 편집이 있는 채로 닫으면 저장할지 되돌릴지 묻습니다

## Scene Controller

미리보기를 위해 아바타, 카메라, 조명, 포스트 프로세싱을 설정합니다.

<img src="docs/images/scene-controller.png" width="420" alt="Scene Controller 창">

- '오빗'과 '자유 비행' 카메라를 플레이 모드에서 마우스와 WASD/QE로 조작합니다
- 나만의 카메라를 씬에 저장할 수 있으며, 카메라는 아바타를 따라갑니다
- 스카이박스, 안개, 바닥을 바꾸고 방향 조명, 회전하는 점 조명 5개, 리플렉션 프로브로 아바타를 비춥니다
- 포스트 프로세싱 프로파일을 바꿔 가며 쓸 수 있습니다. Unity의 Post Processing 패키지가 없으면 창에 있는 버튼으로 설치할 수 있습니다
- 아바타는 슬라이더로 움직이거나 '자동 이동'에 맡길 수 있습니다

## Smart Package

`.unitypackage` 파일을 내보내고 가져옵니다. 충돌은 가져오기 전에 확인할 수 있습니다.

<img src="docs/images/smart-package.png" width="640" alt="Smart Package 창">

- 에셋을 종속된 파일과 함께 내보내고, 누락된 파일의 개수를 표시합니다
- Packages 안의 패키지도 내보낼 수 있으며, 가져오는 프로젝트의 Packages에 들어갑니다
- '구조 유지', '자동 정리', '단일 폴더'로 내보낸 파일의 위치를 정하고, 결과를 트리에서 확인합니다
- 검색, 정렬, 유형 필터를 사용할 수 있고, 확장자나 이름(정규식)으로 파일을 제외할 수 있습니다
- 여러 패키지를 한 번에 가져올 수 있고, 파일을 하나씩 고를 수 있습니다
- 파일마다 신규, 동일, 업데이트, GUID 충돌, 경로 사용 중, 가져올 수 없음을 표시합니다. 충돌하면 덮어쓰기, 건너뛰기, 묻기 중에서 고릅니다

## 변경 이력, 라이선스, 크레딧

- [변경 이력](CHANGELOG.md)
- [MIT 라이선스](LICENSE)
- 제작: [Yan-K](https://github.com/Yan-K)
- VPM 목록: Vistanz ([@JLChnToZ](https://github.com/JLChnToZ))
