using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Monopoly.Board;
using Monopoly.Player;

/// <summary>
/// 모노폴리 에디터 자동화 도구.
///
/// Menu 1) Monopoly ➡ 1. 부동산 데이터(Data) 자동 생성
///   - Assets/Resources/PropertyData/ 폴더에 28개 PropertyData ScriptableObject 에셋을 생성.
///   - 오리지널 모노폴리(미국판) 가격·임대료·건설비를 하드코딩.
///   - 이미 파일이 있으면 덮어쓰지 않고 건너뜀(재실행 안전).
///
/// Menu 2) Monopoly ➡ 2. 씬 타일에 PropertyTile 자동 부착
///   - 씬의 "Tile N" 오브젝트를 찾아, 구매 가능 인덱스에 PropertyTile 이 없으면 추가.
///   - 이미 PropertyTile 이 있으면 PropertyData를 Resources에서 로드 후 주입.
/// </summary>
public static class MonopolyDataGenerator
{
    // ── 에셋 저장 경로 ──────────────────────────────────────────────────────
    private const string ResourceFolder = "Assets/Resources/PropertyData";

    // ───────────────────────────────────────────────────────────────────────
    // ① 부동산 데이터(PropertyData) 에셋 자동 생성
    // ───────────────────────────────────────────────────────────────────────
    [MenuItem("Monopoly/1. 부동산 데이터(Data) 자동 생성")]
    private static void GeneratePropertyDataAssets()
    {
        // 폴더 없으면 생성
        if (!AssetDatabase.IsValidFolder(ResourceFolder))
        {
            Directory.CreateDirectory(ResourceFolder);
            AssetDatabase.Refresh();
            Debug.Log($"[MonopolyDataGenerator] 폴더 생성: {ResourceFolder}");
        }

        var definitions = BuildPropertyDefinitions();
        int created = 0;
        int skipped = 0;

        foreach (var def in definitions)
        {
            string path = $"{ResourceFolder}/{def.fileName}.asset";

            // 이미 존재하면 건너뜀
            if (AssetDatabase.LoadAssetAtPath<PropertyData>(path) != null)
            {
                skipped++;
                continue;
            }

            var asset = ScriptableObject.CreateInstance<PropertyData>();
            ApplyDefinition(asset, def);

            AssetDatabase.CreateAsset(asset, path);
            EditorUtility.SetDirty(asset);
            created++;
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"[MonopolyDataGenerator] ✔ 완료: {created}개 생성, {skipped}개 이미 존재(건너뜀). 저장 경로: {ResourceFolder}");
        EditorUtility.DisplayDialog(
            "부동산 데이터 생성 완료",
            $"✔ {created}개 에셋 생성\n(이미 존재: {skipped}개 건너뜀)\n\n저장 위치: {ResourceFolder}",
            "확인");
    }

    // ───────────────────────────────────────────────────────────────────────
    // ② 씬 타일에 PropertyTile 자동 부착
    // ───────────────────────────────────────────────────────────────────────
    [MenuItem("Monopoly/2. 씬 타일에 PropertyTile 자동 부착")]
    private static void AttachPropertyTilesToScene()
    {
        // 구매 가능한 보드 인덱스 목록 (0=GO, 10=감옥, 20=무료주차, 30=감옥행 등 제외)
        var purchasableIndices = new HashSet<int>(GetPurchasableIndices());

        // "Tile N" 형식으로 씬에서 검색
        var allObjects = GameObject.FindObjectsByType<GameObject>(FindObjectsSortMode.None);

        int attached  = 0;
        int wired     = 0;
        int skipped   = 0;

        foreach (var go in allObjects)
        {
            if (!go.name.StartsWith("Tile ")) continue;
            if (!int.TryParse(go.name.Substring(5), out int idx)) continue;
            if (idx < 0 || idx >= 40) continue;

            if (!purchasableIndices.Contains(idx))
            {
                // 구매 불가 타일 — PropertyTile이 있다면 경고만
                skipped++;
                continue;
            }

            // PropertyTile 없으면 추가
            var pt = go.GetComponent<PropertyTile>();
            if (pt == null)
            {
                pt = Undo.AddComponent<PropertyTile>(go);
                attached++;
                Debug.Log($"[MonopolyDataGenerator] PropertyTile 부착: {go.name} (index {idx})");
            }

            // Resources에서 해당 인덱스의 PropertyData를 찾아 주입
            var allAssets = AssetDatabase.FindAssets("t:PropertyData", new[] { ResourceFolder });
            foreach (var guid in allAssets)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                var pd = AssetDatabase.LoadAssetAtPath<PropertyData>(assetPath);
                if (pd != null && pd.boardIndex == idx)
                {
                    // SerializedObject를 통해 private 필드에 주입
                    var so = new SerializedObject(pt);
                    var prop = so.FindProperty("propertyData");
                    if (prop != null)
                    {
                        prop.objectReferenceValue = pd;
                        so.ApplyModifiedProperties();
                        EditorUtility.SetDirty(pt);
                        wired++;
                        Debug.Log($"[MonopolyDataGenerator] PropertyData 연결: {go.name} ← {pd.propertyName}");
                    }
                    break;
                }
            }
        }

        if (attached == 0 && wired == 0 && skipped == 0)
        {
            EditorUtility.DisplayDialog(
                "씬 타일 검색 실패",
                "'Tile N' 이름 형식의 오브젝트를 씬에서 찾을 수 없습니다.\n\n먼저 'Monopoly → Generate 3D Board' 를 실행하세요.",
                "확인");
            return;
        }

        EditorSceneManager_MarkDirty();

        Debug.Log($"[MonopolyDataGenerator] ✔ PropertyTile 부착: {attached}개 | PropertyData 연결: {wired}개 | 건너뜀: {skipped}개");
        EditorUtility.DisplayDialog(
            "씬 타일 PropertyTile 부착 완료",
            $"✔ PropertyTile 신규 부착: {attached}개\n✔ PropertyData 연결: {wired}개\n(비구매 타일 건너뜀: {skipped}개)\n\n씬을 저장하는 것을 잊지 마세요!",
            "확인");
    }

    // ───────────────────────────────────────────────────────────────────────
    // ③ PlayerPrefab에 PlayerData 자동 부착
    // ───────────────────────────────────────────────────────────────────────
    [MenuItem("Monopoly/3. PlayerPrefab에 PlayerData 자동 부착")]
    private static void AttachPlayerDataToPrefab()
    {
        // 흔히 사용하는 프리팹 경로 후보를 순서대로 탐색
        string[] candidatePaths =
        {
            "Assets/PlayerPrefab.prefab",
            "Assets/Prefabs/PlayerPrefab.prefab",
            "Assets/Resources/PlayerPrefab.prefab",
            "Assets/Prefabs/Player.prefab",
        };

        string foundPath = null;
        foreach (var path in candidatePaths)
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) != null)
            {
                foundPath = path;
                break;
            }
        }

        // 자동 탐색 실패 시 수동 선택 다이얼로그
        if (foundPath == null)
        {
            string manual = EditorUtility.OpenFilePanel(
                "PlayerPrefab을 선택하세요",
                "Assets",
                "prefab");

            if (string.IsNullOrEmpty(manual))
            {
                EditorUtility.DisplayDialog("취소됨", "프리팹이 선택되지 않았습니다.", "확인");
                return;
            }

            // 절대 경로 → Assets 상대 경로 변환
            foundPath = "Assets" + manual.Substring(Application.dataPath.Length);
        }

        // 프리팹 열기 → 컴포넌트 확인 및 추가 → 저장
        var prefabContents = PrefabUtility.LoadPrefabContents(foundPath);
        bool dirty = false;
        var messages = new System.Text.StringBuilder();

        // 1) NetworkObject — NGO 필수
        if (prefabContents.GetComponent<Unity.Netcode.NetworkObject>() == null)
        {
            prefabContents.AddComponent<Unity.Netcode.NetworkObject>();
            messages.AppendLine("✔ NetworkObject 추가");
            dirty = true;
        }
        else
        {
            messages.AppendLine("✔ NetworkObject 이미 존재");
        }

        // 2) PlayerData — 지갑·소유 부동산·감옥 상태·표시 이름
        if (prefabContents.GetComponent<PlayerData>() == null)
        {
            prefabContents.AddComponent<PlayerData>();
            messages.AppendLine("✔ PlayerData 추가");
            dirty = true;
        }
        else
        {
            messages.AppendLine("✔ PlayerData 이미 존재");
        }

        if (dirty)
        {
            PrefabUtility.SaveAsPrefabAsset(prefabContents, foundPath);
            messages.AppendLine($"\n프리팹 저장됨: {foundPath}");
        }
        else
        {
            messages.AppendLine("\n변경 사항 없음 (이미 완전히 설정됨).");
        }

        PrefabUtility.UnloadPrefabContents(prefabContents);
        AssetDatabase.Refresh();

        Debug.Log($"[MonopolyDataGenerator] PlayerPrefab 설정 완료:\n{messages}");
        EditorUtility.DisplayDialog("PlayerPrefab 설정 완료", messages.ToString(), "확인");
    }

    // ───────────────────────────────────────────────────────────────────────
    // ④ 잔액 UI 자동 생성 및 GameplayUIManager 연결
    // ───────────────────────────────────────────────────────────────────────
    [MenuItem("Monopoly/4. 잔액 UI 자동 생성 및 연결")]
    private static void CreateAndWireMoneyUI()
    {
        // ── Step 1: GameplayCanvas 탐색 ────────────────────────────────────
        // 이름이 다를 경우: 아래 상수를 프로젝트에 맞게 변경하세요.
        const string canvasName = "GameplayCanvas";

        var canvasGO = GameObject.Find(canvasName);
        if (canvasGO == null)
        {
            // "GameplayCanvas" 없으면 씬의 모든 Canvas 중 첫 번째를 사용
            var fallback = Object.FindFirstObjectByType<Canvas>();
            if (fallback != null)
            {
                canvasGO = fallback.gameObject;
                Debug.LogWarning($"[MonopolyDataGenerator] '{canvasName}' 없음 — " +
                                 $"'{canvasGO.name}' Canvas를 대신 사용합니다.");
            }
        }

        if (canvasGO == null)
        {
            EditorUtility.DisplayDialog(
                "Canvas를 찾을 수 없음",
                $"씬에서 '{canvasName}' 또는 Canvas 오브젝트를 찾지 못했습니다.\n\n" +
                "먼저 'Monopoly → 게임플레이 UI 생성' 또는 수동으로 Canvas를 추가하세요.",
                "확인");
            return;
        }

        // ── Step 2: MoneyText TMP 오브젝트 생성 or 재사용 ──────────────────
        const string textName = "MoneyText";

        // 이미 존재하는지 확인 (Canvas 하위에서만)
        TextMeshProUGUI tmp = null;
        var canvas = canvasGO.GetComponent<Canvas>();
        foreach (Transform child in canvasGO.transform)
        {
            if (child.name == textName)
            {
                tmp = child.GetComponent<TextMeshProUGUI>();
                if (tmp != null)
                {
                    Debug.Log($"[MonopolyDataGenerator] '{textName}' 이미 존재 — 기존 오브젝트를 재사용합니다.");
                    break;
                }
            }
        }

        bool isNew = (tmp == null);
        if (isNew)
        {
            var textGO = new GameObject(textName, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            Undo.RegisterCreatedObjectUndo(textGO, "Create MoneyText");
            textGO.transform.SetParent(canvasGO.transform, false);
            tmp = textGO.GetComponent<TextMeshProUGUI>();
        }

        // ── Step 3: RectTransform — Top-Left 앵커, 위치 (20, -20), 크기 300×60 ─
        var rt = tmp.GetComponent<RectTransform>();
        Undo.RecordObject(rt, "Setup MoneyText RectTransform");

        rt.anchorMin = new Vector2(0f, 1f);   // Top-Left
        rt.anchorMax = new Vector2(0f, 1f);   // Top-Left
        rt.pivot     = new Vector2(0f, 1f);   // Top-Left 기준
        rt.anchoredPosition = new Vector2(20f, -20f);
        rt.sizeDelta        = new Vector2(300f, 60f);

        // ── Step 4: TextMeshProUGUI 스타일 설정 ────────────────────────────
        Undo.RecordObject(tmp, "Setup MoneyText TMP");

        tmp.text      = "$ ---";
        tmp.fontSize  = 36;
        tmp.fontStyle = FontStyles.Bold;
        tmp.color     = new Color(0.988f, 0.937f, 0.196f);  // 노란색 (#FFF032)
        tmp.alignment = TextAlignmentOptions.Left;

        EditorUtility.SetDirty(tmp);
        EditorUtility.SetDirty(tmp.gameObject);

        // ── Step 5: GameplayUIManager.moneyText 필드에 자동 주입 ───────────
        // SerializedObject 를 통해 private [SerializeField] 에 안전하게 씁니다.
        var uiManager = Object.FindFirstObjectByType<Monopoly.Core.GameplayUIManager>(FindObjectsInactive.Include);
        bool wired    = false;

        if (uiManager != null)
        {
            Undo.RecordObject(uiManager, "Wire MoneyText to GameplayUIManager");
            var so   = new SerializedObject(uiManager);
            var prop = so.FindProperty("moneyText");

            if (prop != null)
            {
                prop.objectReferenceValue = tmp;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(uiManager);
                wired = true;
                Debug.Log($"[MonopolyDataGenerator] ✔ GameplayUIManager.moneyText 연결 완료.");
            }
            else
            {
                Debug.LogWarning("[MonopolyDataGenerator] 'moneyText' 직렬화 필드를 찾지 못함 — " +
                                 "GameplayUIManager 의 [SerializeField] 선언을 확인하세요.");
            }
        }
        else
        {
            Debug.LogWarning("[MonopolyDataGenerator] GameplayUIManager 를 씬에서 찾지 못했습니다. " +
                             "수동으로 moneyText 슬롯에 MoneyText 를 연결하세요.");
        }

        // ── Step 6: 씬 더티 마킹 → Ctrl+S 저장 가능 ──────────────────────
        EditorSceneManager_MarkDirty();

        string result = isNew ? "새로 생성" : "기존 재사용";
        string wireMsg = wired
            ? "✔ GameplayUIManager.moneyText 연결 성공"
            : "⚠ GameplayUIManager 를 찾지 못해 수동 연결 필요";

        Debug.Log($"[MonopolyDataGenerator] ✔ 잔액 UI 완료 — MoneyText({result}), Canvas='{canvasGO.name}'");
        EditorUtility.DisplayDialog(
            "잔액 UI 생성 완료",
            $"MoneyText ({result})\n" +
            $"  위치: (20, -20) | 크기: 300×60\n" +
            $"  폰트: 36px Bold | 색상: 노란색\n\n" +
            $"{wireMsg}\n\n" +
            "씬을 저장하세요 (Ctrl+S).",
            "확인");
    }

    // ───────────────────────────────────────────────────────────────────────
    // ⑤ 구매 팝업 UI 자동 생성 및 GameplayUIManager 연결
    // ───────────────────────────────────────────────────────────────────────
    [MenuItem("Monopoly/5. 구매 팝업 UI 자동 생성 및 연결")]
    private static void CreatePurchasePopupUI()
    {
        // ── Step 1: GameplayCanvas 탐색 ────────────────────────────────────
        const string canvasName = "GameplayCanvas";
        var canvasGO = GameObject.Find(canvasName);
        if (canvasGO == null)
        {
            var fallback = Object.FindFirstObjectByType<Canvas>();
            if (fallback != null)
            {
                canvasGO = fallback.gameObject;
                Debug.LogWarning($"[MonopolyDataGenerator] '{canvasName}' 없음 — '{canvasGO.name}' Canvas를 대신 사용합니다.");
            }
        }

        if (canvasGO == null)
        {
            EditorUtility.DisplayDialog(
                "Canvas를 찾을 수 없음",
                $"씬에서 '{canvasName}' 또는 Canvas 오브젝트를 찾지 못했습니다.\n\n먼저 Canvas를 씬에 추가하세요.",
                "확인");
            return;
        }

        // ── Step 2: PurchasePopupPanel 생성 or 재사용 ──────────────────────
        const string popupName = "PurchasePopupPanel";
        GameObject popupGO = null;

        // Canvas 하위에 이미 존재하는지 확인
        foreach (Transform child in canvasGO.transform)
        {
            if (child.name == popupName) { popupGO = child.gameObject; break; }
        }

        bool isNewPopup = (popupGO == null);
        if (isNewPopup)
        {
            popupGO = new GameObject(popupName, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            Undo.RegisterCreatedObjectUndo(popupGO, "Create PurchasePopupPanel");
            popupGO.transform.SetParent(canvasGO.transform, false);
        }

        // ── Step 3: 패널 RectTransform — 화면 중앙, 500×300 ────────────────
        var panelRT = popupGO.GetComponent<RectTransform>();
        Undo.RecordObject(panelRT, "Setup PurchasePopupPanel RectTransform");
        panelRT.anchorMin       = new Vector2(0.5f, 0.5f);
        panelRT.anchorMax       = new Vector2(0.5f, 0.5f);
        panelRT.pivot           = new Vector2(0.5f, 0.5f);
        panelRT.anchoredPosition = Vector2.zero;
        panelRT.sizeDelta       = new Vector2(500f, 300f);

        // ── Step 4: 배경 Image — 반투명 검은색 ─────────────────────────────
        var panelImage = popupGO.GetComponent<Image>();
        Undo.RecordObject(panelImage, "Setup PurchasePopupPanel Image");
        panelImage.color = new Color(0f, 0f, 0f, 0.87f);
        EditorUtility.SetDirty(panelImage);

        // ── Step 5: 자식 UI 요소 생성 헬퍼 ────────────────────────────────
        TextMeshProUGUI titleTMP  = GetOrCreateTMP(popupGO, "TitleText");
        TextMeshProUGUI priceTMP  = GetOrCreateTMP(popupGO, "PriceText");
        Button          buyBtn    = GetOrCreateButton(popupGO, "BuyButton");
        Button          passBtn   = GetOrCreateButton(popupGO, "PassButton");

        // ── Step 6: TitleText 설정 (상단 중앙) ─────────────────────────────
        var titleRT = titleTMP.GetComponent<RectTransform>();
        titleRT.anchorMin        = new Vector2(0f, 1f);
        titleRT.anchorMax        = new Vector2(1f, 1f);
        titleRT.pivot            = new Vector2(0.5f, 1f);
        titleRT.anchoredPosition = new Vector2(0f, -20f);
        titleRT.sizeDelta        = new Vector2(-40f, 60f);
        titleTMP.text            = "이 땅을 구매하시겠습니까?";
        titleTMP.fontSize        = 28;
        titleTMP.fontStyle       = FontStyles.Bold;
        titleTMP.color           = Color.white;
        titleTMP.alignment       = TextAlignmentOptions.Center;
        EditorUtility.SetDirty(titleTMP);

        // ── Step 7: PriceText 설정 (중앙) ──────────────────────────────────
        var priceRT = priceTMP.GetComponent<RectTransform>();
        priceRT.anchorMin        = new Vector2(0f, 0.5f);
        priceRT.anchorMax        = new Vector2(1f, 0.5f);
        priceRT.pivot            = new Vector2(0.5f, 0.5f);
        priceRT.anchoredPosition = new Vector2(0f, 30f);
        priceRT.sizeDelta        = new Vector2(-40f, 50f);
        priceTMP.text            = "가격: $ 0";
        priceTMP.fontSize        = 24;
        priceTMP.color           = new Color(0.988f, 0.937f, 0.196f); // 노란색
        priceTMP.alignment       = TextAlignmentOptions.Center;
        EditorUtility.SetDirty(priceTMP);

        // ── Step 8: BuyButton 설정 (하단 왼쪽, 초록색) ─────────────────────
        var buyRT = buyBtn.GetComponent<RectTransform>();
        buyRT.anchorMin        = new Vector2(0.5f, 0f);
        buyRT.anchorMax        = new Vector2(0.5f, 0f);
        buyRT.pivot            = new Vector2(1f, 0f);
        buyRT.anchoredPosition = new Vector2(-20f, 20f);
        buyRT.sizeDelta        = new Vector2(190f, 60f);
        var buyImage = buyBtn.GetComponent<Image>();
        buyImage.color         = new Color(0.18f, 0.65f, 0.18f); // 초록
        buyBtn.targetGraphic   = buyImage;
        SetButtonLabel(buyBtn, "구매(Buy)");
        EditorUtility.SetDirty(buyBtn);

        // ── Step 9: PassButton 설정 (하단 오른쪽, 빨간색) ──────────────────
        var passRT = passBtn.GetComponent<RectTransform>();
        passRT.anchorMin        = new Vector2(0.5f, 0f);
        passRT.anchorMax        = new Vector2(0.5f, 0f);
        passRT.pivot            = new Vector2(0f, 0f);
        passRT.anchoredPosition = new Vector2(20f, 20f);
        passRT.sizeDelta        = new Vector2(190f, 60f);
        var passImage = passBtn.GetComponent<Image>();
        passImage.color         = new Color(0.75f, 0.10f, 0.10f); // 빨간색
        passBtn.targetGraphic   = passImage;
        SetButtonLabel(passBtn, "패스(Pass)");
        EditorUtility.SetDirty(passBtn);

        // ── Step 10: 팝업 기본 비활성화 ────────────────────────────────────
        Undo.RecordObject(popupGO, "Deactivate PurchasePopupPanel");
        popupGO.SetActive(false);
        EditorUtility.SetDirty(popupGO);

        // ── Step 11: GameplayUIManager 필드 자동 연결 ──────────────────────
        var uiManager = Object.FindFirstObjectByType<Monopoly.Core.GameplayUIManager>(FindObjectsInactive.Include);
        bool wired = false;
        var wireLog = new System.Text.StringBuilder();

        if (uiManager != null)
        {
            Undo.RecordObject(uiManager, "Wire PurchasePopup to GameplayUIManager");
            var so = new SerializedObject(uiManager);

            WireField(so, "purchasePopupPanel", popupGO,          wireLog);
            WireField(so, "purchaseTitleText",  titleTMP,         wireLog);
            WireField(so, "purchasePriceText",  priceTMP,         wireLog);
            WireField(so, "buyButton",          buyBtn,           wireLog);
            WireField(so, "passButton",         passBtn,          wireLog);

            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(uiManager);
            wired = true;
            Debug.Log($"[MonopolyDataGenerator] ✔ GameplayUIManager 팝업 필드 연결:\n{wireLog}");
        }
        else
        {
            Debug.LogWarning("[MonopolyDataGenerator] GameplayUIManager를 씬에서 찾지 못함 — 수동 연결 필요.");
        }

        // ── Step 12: 씬 더티 마킹 ──────────────────────────────────────────
        EditorSceneManager_MarkDirty();

        string newOrReuse = isNewPopup ? "새로 생성" : "기존 재사용";
        string wireResult = wired
            ? "✔ GameplayUIManager 5개 필드 자동 연결 성공"
            : "⚠ GameplayUIManager를 찾지 못해 수동 연결 필요";

        Debug.Log($"[MonopolyDataGenerator] ✔ 구매 팝업 UI 완료 ({newOrReuse}), Canvas='{canvasGO.name}'");
        EditorUtility.DisplayDialog(
            "구매 팝업 UI 생성 완료",
            $"PurchasePopupPanel ({newOrReuse})\n" +
            $"  크기: 500×300 | 위치: 화면 중앙\n" +
            $"  배경: 반투명 검은색\n" +
            $"  자식: TitleText / PriceText / BuyButton(초록) / PassButton(빨강)\n" +
            $"  상태: 비활성(SetActive false)\n\n" +
            $"{wireResult}\n\n" +
            "씬을 저장하세요 (Ctrl+S).",
            "확인");
    }

    // ── 팝업 자식 헬퍼: TMP 텍스트 생성 or 재사용 ────────────────────────
    private static TextMeshProUGUI GetOrCreateTMP(GameObject parent, string name)
    {
        foreach (Transform child in parent.transform)
        {
            if (child.name == name)
            {
                var existing = child.GetComponent<TextMeshProUGUI>();
                if (existing != null) return existing;
            }
        }
        var go  = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        Undo.RegisterCreatedObjectUndo(go, $"Create {name}");
        go.transform.SetParent(parent.transform, false);
        return go.GetComponent<TextMeshProUGUI>();
    }

    // ── 팝업 자식 헬퍼: Button 생성 or 재사용 ────────────────────────────
    private static Button GetOrCreateButton(GameObject parent, string name)
    {
        foreach (Transform child in parent.transform)
        {
            if (child.name == name)
            {
                var existing = child.GetComponent<Button>();
                if (existing != null) return existing;
            }
        }
        var go  = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
        Undo.RegisterCreatedObjectUndo(go, $"Create {name}");
        go.transform.SetParent(parent.transform, false);
        return go.GetComponent<Button>();
    }

    // ── 버튼에 TMP 라벨 자식 설정 ────────────────────────────────────────
    private static void SetButtonLabel(Button btn, string labelText)
    {
        // 기존 Text 자식 재사용
        TextMeshProUGUI label = null;
        foreach (Transform child in btn.transform)
        {
            label = child.GetComponent<TextMeshProUGUI>();
            if (label != null) break;
        }

        if (label == null)
        {
            var labelGO = new GameObject("Text", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            Undo.RegisterCreatedObjectUndo(labelGO, $"Create Button Label");
            labelGO.transform.SetParent(btn.transform, false);
            label = labelGO.GetComponent<TextMeshProUGUI>();
        }

        var rt = label.GetComponent<RectTransform>();
        rt.anchorMin        = Vector2.zero;
        rt.anchorMax        = Vector2.one;
        rt.sizeDelta        = Vector2.zero;
        rt.anchoredPosition = Vector2.zero;

        label.text      = labelText;
        label.fontSize  = 22;
        label.fontStyle = FontStyles.Bold;
        label.color     = Color.white;
        label.alignment = TextAlignmentOptions.Center;
        EditorUtility.SetDirty(label);
    }

    // ── SerializedObject 필드 주입 헬퍼 ─────────────────────────────────
    private static void WireField(SerializedObject so, string fieldName, Object value, System.Text.StringBuilder log)
    {
        var prop = so.FindProperty(fieldName);
        if (prop != null)
        {
            prop.objectReferenceValue = value;
            log.AppendLine($"  ✔ {fieldName} → {value?.name}");
        }
        else
        {
            log.AppendLine($"  ⚠ '{fieldName}' 필드를 찾지 못함");
            Debug.LogWarning($"[MonopolyDataGenerator] SerializedProperty '{fieldName}' 없음 — " +
                             "GameplayUIManager의 [SerializeField] 선언을 확인하세요.");
        }
    }

    // ── 씬 더티 마킹 (UnityEditor.SceneManagement 없이 호환성 유지) ──────────
    private static void EditorSceneManager_MarkDirty()
    {
        // 현재 열린 씬 더티 마킹
        foreach (var go in GameObject.FindObjectsByType<GameObject>(FindObjectsSortMode.None))
        {
            if (go.scene.IsValid())
            {
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(go.scene);
                break;
            }
        }
    }

    // ── 구매 가능 타일 인덱스 목록 ────────────────────────────────────────
    private static int[] GetPurchasableIndices() => new[]
    {
        //  Brown
        1, 3,
        //  LightBlue
        6, 8, 9,
        //  Pink (Magenta)
        11, 13, 14,
        //  Orange
        16, 18, 19,
        //  Red
        21, 23, 24,
        //  Yellow
        26, 27, 29,
        //  Green
        31, 32, 34,
        //  DarkBlue
        37, 39,
        //  Stations (Railroad)
        5, 15, 25, 35,
        //  Utilities
        12, 28
    };

    // ── PropertyData 필드 채우기 ──────────────────────────────────────────
    private static void ApplyDefinition(PropertyData asset, PropDef def)
    {
        asset.propertyName  = def.propertyName;
        asset.colorGroup    = def.colorGroup;
        asset.boardIndex    = def.boardIndex;
        asset.purchasePrice = def.purchasePrice;
        asset.mortgageValue = def.purchasePrice / 2;
        asset.houseCost     = def.houseCost;
        asset.baseRent      = def.baseRent;
        asset.rent1House    = def.rent1House;
        asset.rent2Houses   = def.rent2Houses;
        asset.rent3Houses   = def.rent3Houses;
        asset.rent4Houses   = def.rent4Houses;
        asset.rentHotel     = def.rentHotel;
        asset.bannerColor   = def.bannerColor;
    }

    // ── 정의 구조체 ───────────────────────────────────────────────────────
    private struct PropDef
    {
        public string     fileName;
        public string     propertyName;
        public ColorGroup colorGroup;
        public int        boardIndex;
        public int        purchasePrice;
        public int        houseCost;
        public int        baseRent;
        public int        rent1House;
        public int        rent2Houses;
        public int        rent3Houses;
        public int        rent4Houses;
        public int        rentHotel;
        public Color      bannerColor;
    }

    // ── 오리지널 모노폴리(미국판) 전체 데이터 ────────────────────────────
    private static List<PropDef> BuildPropertyDefinitions()
    {
        // 컬러 팔레트 (원본 보드 색상 근사)
        Color brown     = new Color(0.588f, 0.294f, 0.000f);
        Color lightBlue = new Color(0.678f, 0.847f, 0.902f);
        Color pink      = new Color(0.847f, 0.357f, 0.624f);
        Color orange    = new Color(1.000f, 0.647f, 0.000f);
        Color red       = new Color(0.862f, 0.082f, 0.082f);
        Color yellow    = new Color(0.988f, 0.945f, 0.196f);
        Color green     = new Color(0.000f, 0.565f, 0.255f);
        Color darkBlue  = new Color(0.000f, 0.118f, 0.502f);
        Color stationC  = new Color(0.200f, 0.200f, 0.200f);
        Color utilityC  = new Color(0.850f, 0.850f, 0.850f);

        return new List<PropDef>
        {
            // ── Brown (갈색) ─────────────────────────────────────────────
            new PropDef { fileName="Prop_01_Mediterranean",  propertyName="지중해 거리",      colorGroup=ColorGroup.Brown,    boardIndex=1,
                purchasePrice=60,  houseCost=50,  baseRent=2,  rent1House=10, rent2Houses=30,  rent3Houses=90,  rent4Houses=160, rentHotel=250, bannerColor=brown },
            new PropDef { fileName="Prop_03_Baltic",         propertyName="발틱 거리",        colorGroup=ColorGroup.Brown,    boardIndex=3,
                purchasePrice=60,  houseCost=50,  baseRent=4,  rent1House=20, rent2Houses=60,  rent3Houses=180, rent4Houses=320, rentHotel=450, bannerColor=brown },

            // ── LightBlue (하늘색) ───────────────────────────────────────
            new PropDef { fileName="Prop_06_Oriental",       propertyName="오리엔탈 거리",    colorGroup=ColorGroup.LightBlue, boardIndex=6,
                purchasePrice=100, houseCost=50,  baseRent=6,  rent1House=30, rent2Houses=90,  rent3Houses=270, rent4Houses=400, rentHotel=550, bannerColor=lightBlue },
            new PropDef { fileName="Prop_08_Vermont",        propertyName="버몬트 거리",      colorGroup=ColorGroup.LightBlue, boardIndex=8,
                purchasePrice=100, houseCost=50,  baseRent=6,  rent1House=30, rent2Houses=90,  rent3Houses=270, rent4Houses=400, rentHotel=550, bannerColor=lightBlue },
            new PropDef { fileName="Prop_09_Connecticut",    propertyName="커네티컷 거리",    colorGroup=ColorGroup.LightBlue, boardIndex=9,
                purchasePrice=120, houseCost=50,  baseRent=8,  rent1House=40, rent2Houses=100, rent3Houses=300, rent4Houses=450, rentHotel=600, bannerColor=lightBlue },

            // ── Pink (분홍색) ────────────────────────────────────────────
            new PropDef { fileName="Prop_11_StCharles",      propertyName="세인트찰스 광장",  colorGroup=ColorGroup.Pink,     boardIndex=11,
                purchasePrice=140, houseCost=100, baseRent=10, rent1House=50, rent2Houses=150, rent3Houses=450, rent4Houses=625, rentHotel=750, bannerColor=pink },
            new PropDef { fileName="Prop_13_States",         propertyName="스테이츠 거리",    colorGroup=ColorGroup.Pink,     boardIndex=13,
                purchasePrice=140, houseCost=100, baseRent=10, rent1House=50, rent2Houses=150, rent3Houses=450, rent4Houses=625, rentHotel=750, bannerColor=pink },
            new PropDef { fileName="Prop_14_Virginia",       propertyName="버지니아 거리",    colorGroup=ColorGroup.Pink,     boardIndex=14,
                purchasePrice=160, houseCost=100, baseRent=12, rent1House=60, rent2Houses=180, rent3Houses=500, rent4Houses=700, rentHotel=900, bannerColor=pink },

            // ── Orange (주황색) ──────────────────────────────────────────
            new PropDef { fileName="Prop_16_StJames",        propertyName="세인트제임스 광장", colorGroup=ColorGroup.Orange,   boardIndex=16,
                purchasePrice=180, houseCost=100, baseRent=14, rent1House=70, rent2Houses=200, rent3Houses=550, rent4Houses=750, rentHotel=950,  bannerColor=orange },
            new PropDef { fileName="Prop_18_Tennessee",      propertyName="테네시 거리",      colorGroup=ColorGroup.Orange,   boardIndex=18,
                purchasePrice=180, houseCost=100, baseRent=14, rent1House=70, rent2Houses=200, rent3Houses=550, rent4Houses=750, rentHotel=950,  bannerColor=orange },
            new PropDef { fileName="Prop_19_NewYork",        propertyName="뉴욕 거리",        colorGroup=ColorGroup.Orange,   boardIndex=19,
                purchasePrice=200, houseCost=100, baseRent=16, rent1House=80, rent2Houses=220, rent3Houses=600, rent4Houses=800, rentHotel=1000, bannerColor=orange },

            // ── Red (빨강) ───────────────────────────────────────────────
            new PropDef { fileName="Prop_21_Kentucky",       propertyName="켄터키 거리",      colorGroup=ColorGroup.Red,      boardIndex=21,
                purchasePrice=220, houseCost=150, baseRent=18, rent1House=90, rent2Houses=250, rent3Houses=700, rent4Houses=875, rentHotel=1050, bannerColor=red },
            new PropDef { fileName="Prop_23_Indiana",        propertyName="인디애나 거리",    colorGroup=ColorGroup.Red,      boardIndex=23,
                purchasePrice=220, houseCost=150, baseRent=18, rent1House=90, rent2Houses=250, rent3Houses=700, rent4Houses=875, rentHotel=1050, bannerColor=red },
            new PropDef { fileName="Prop_24_Illinois",       propertyName="일리노이 거리",    colorGroup=ColorGroup.Red,      boardIndex=24,
                purchasePrice=240, houseCost=150, baseRent=20, rent1House=100,rent2Houses=300, rent3Houses=750, rent4Houses=925, rentHotel=1100, bannerColor=red },

            // ── Yellow (노랑) ────────────────────────────────────────────
            new PropDef { fileName="Prop_26_Atlantic",       propertyName="애틀랜틱 거리",    colorGroup=ColorGroup.Yellow,   boardIndex=26,
                purchasePrice=260, houseCost=150, baseRent=22, rent1House=110,rent2Houses=330, rent3Houses=800, rent4Houses=975, rentHotel=1150, bannerColor=yellow },
            new PropDef { fileName="Prop_27_Ventnor",        propertyName="벤트너 거리",      colorGroup=ColorGroup.Yellow,   boardIndex=27,
                purchasePrice=260, houseCost=150, baseRent=22, rent1House=110,rent2Houses=330, rent3Houses=800, rent4Houses=975, rentHotel=1150, bannerColor=yellow },
            new PropDef { fileName="Prop_29_MarvinGardens",  propertyName="마빈 가든",        colorGroup=ColorGroup.Yellow,   boardIndex=29,
                purchasePrice=280, houseCost=150, baseRent=24, rent1House=120,rent2Houses=360, rent3Houses=850, rent4Houses=1025,rentHotel=1200, bannerColor=yellow },

            // ── Green (초록) ─────────────────────────────────────────────
            new PropDef { fileName="Prop_31_Pacific",        propertyName="퍼시픽 거리",      colorGroup=ColorGroup.Green,    boardIndex=31,
                purchasePrice=300, houseCost=200, baseRent=26, rent1House=130,rent2Houses=390, rent3Houses=900, rent4Houses=1100,rentHotel=1275, bannerColor=green },
            new PropDef { fileName="Prop_32_NorthCarolina",  propertyName="노스캐롤라이나 거리",colorGroup=ColorGroup.Green,   boardIndex=32,
                purchasePrice=300, houseCost=200, baseRent=26, rent1House=130,rent2Houses=390, rent3Houses=900, rent4Houses=1100,rentHotel=1275, bannerColor=green },
            new PropDef { fileName="Prop_34_Pennsylvania",   propertyName="펜실베이니아 거리", colorGroup=ColorGroup.Green,   boardIndex=34,
                purchasePrice=320, houseCost=200, baseRent=28, rent1House=150,rent2Houses=450, rent3Houses=1000,rent4Houses=1200,rentHotel=1400, bannerColor=green },

            // ── DarkBlue (진청색) ────────────────────────────────────────
            new PropDef { fileName="Prop_37_ParkPlace",      propertyName="파크 플레이스",    colorGroup=ColorGroup.DarkBlue, boardIndex=37,
                purchasePrice=350, houseCost=200, baseRent=35, rent1House=175,rent2Houses=500, rent3Houses=1100,rent4Houses=1300,rentHotel=1500, bannerColor=darkBlue },
            new PropDef { fileName="Prop_39_Boardwalk",      propertyName="보드워크",         colorGroup=ColorGroup.DarkBlue, boardIndex=39,
                purchasePrice=400, houseCost=200, baseRent=50, rent1House=200,rent2Houses=600, rent3Houses=1400,rent4Houses=1700,rentHotel=2000, bannerColor=darkBlue },

            // ── Stations / Railroad (기차역) ─────────────────────────────
            // Rent: 1역=25, 2역=50, 3역=100, 4역=200 → baseRent는 CalculateRent에서 동적 계산이므로 단일역 값 저장
            new PropDef { fileName="Prop_05_ReadingRR",      propertyName="리딩 철도역",      colorGroup=ColorGroup.Station,  boardIndex=5,
                purchasePrice=200, houseCost=0, baseRent=25, rent1House=50, rent2Houses=100, rent3Houses=200, rent4Houses=200, rentHotel=200, bannerColor=stationC },
            new PropDef { fileName="Prop_15_PennsylvaniaRR", propertyName="펜실베이니아 철도역",colorGroup=ColorGroup.Station, boardIndex=15,
                purchasePrice=200, houseCost=0, baseRent=25, rent1House=50, rent2Houses=100, rent3Houses=200, rent4Houses=200, rentHotel=200, bannerColor=stationC },
            new PropDef { fileName="Prop_25_BOAndORR",       propertyName="B&O 철도역",       colorGroup=ColorGroup.Station,  boardIndex=25,
                purchasePrice=200, houseCost=0, baseRent=25, rent1House=50, rent2Houses=100, rent3Houses=200, rent4Houses=200, rentHotel=200, bannerColor=stationC },
            new PropDef { fileName="Prop_35_ShortLineRR",    propertyName="쇼트라인 철도역",  colorGroup=ColorGroup.Station,  boardIndex=35,
                purchasePrice=200, houseCost=0, baseRent=25, rent1House=50, rent2Houses=100, rent3Houses=200, rent4Houses=200, rentHotel=200, bannerColor=stationC },

            // ── Utilities (유틸리티) ─────────────────────────────────────
            // 임대료는 PropertyTile.CalculateRent()에서 주사위×4(1개) 또는 ×10(2개) 처리
            new PropDef { fileName="Prop_12_ElectricCompany",propertyName="전력 회사",        colorGroup=ColorGroup.Utility,  boardIndex=12,
                purchasePrice=150, houseCost=0, baseRent=28, rent1House=0, rent2Houses=0, rent3Houses=0, rent4Houses=0, rentHotel=0, bannerColor=utilityC },
            new PropDef { fileName="Prop_28_WaterWorks",     propertyName="수도 회사",        colorGroup=ColorGroup.Utility,  boardIndex=28,
                purchasePrice=150, houseCost=0, baseRent=28, rent1House=0, rent2Houses=0, rent3Houses=0, rent4Houses=0, rentHotel=0, bannerColor=utilityC },
        };
    }
}
