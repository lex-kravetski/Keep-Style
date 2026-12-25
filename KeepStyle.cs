using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection.Emit;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KeepStyle
{
    public sealed class KeepStyleMod : SGCodeMod
    {
        [Serializable]
        private sealed class SaveData
        {
            public List<StyleRule> keepStyles = new List<StyleRule>();
            public List<StyleRule> pendingStyles = new List<StyleRule>();
            public List<ZoneStyleRule> constructionStyles = new List<ZoneStyleRule>();
            public List<LotContext> lotContexts = new List<LotContext>();
            public List<GroupState> styleGroups = new List<GroupState>();
        }

        [Serializable]
        private sealed class StyleRule
        {
            public int lotIndex;
            public string styleId;
        }

        [Serializable]
        private sealed class ZoneStyleRule
        {
            public int zoneType;
            public string styleId;
            public string context;
        }

        [Serializable]
        private sealed class LotContext
        {
            public int lotIndex;
            public string context;
        }

        [Serializable]
        private sealed class GroupState
        {
            public string group;
            public bool collapsed;
        }

        [Serializable]
        private sealed class StyleGroupSettings
        {
            public List<GroupState> groups = new List<GroupState>();
        }

        private sealed class ConstructionUi
        {
            public Button button;
            public BuildingSets family;
            public int zoneType;
            public RectTransform colorDropdown;
            public RectTransform colorCaption;
            public Vector2 colorPosition;
            public Vector2 captionPosition;
            public Vector2 colorAnchoredPosition;
            public Vector2 captionAnchoredPosition;
            public bool layoutConfigured;
            public string displayedChoice;
            public StyleChoice decodedChoice;
            public string tooltip;
            public string tooltipChoice;
            public BuildingSets tooltipFamily;
            public readonly List<string> ids = new List<string>();
            public readonly List<string> labels = new List<string>();
            public readonly List<string> groups = new List<string>();
        }

        private sealed class StyleOption
        {
            public string id;
            public string label;
            public string group;
            public bool entireGroup;
            public int index = -1;
            public BuildingSets family;
        }

        [Serializable]
        private sealed class StyleChoice
        {
            public string id;
            public string group;
            public bool entireGroup;
        }

        private const string ChoicePrefix = "keepstyle:choice:";
        private const string LegacyBuiltInGroupName = "In-Game";
        private const string BuiltInGroupName = "Built-In";

        private static string NormalizeStyleGroup(string group)
        {
            return string.Equals(group, LegacyBuiltInGroupName, StringComparison.Ordinal) ? BuiltInGroupName : group;
        }

        private static string EncodeChoice(string id, string group, bool entireGroup)
        {
            return ChoicePrefix + JsonUtility.ToJson(new StyleChoice { id = id, group = NormalizeStyleGroup(group), entireGroup = entireGroup });
        }

        private static StyleChoice DecodeChoice(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (!value.StartsWith(ChoicePrefix, StringComparison.Ordinal)) return new StyleChoice { id = value };
            try
            {
                StyleChoice choice = JsonUtility.FromJson<StyleChoice>(value.Substring(ChoicePrefix.Length));
                if (choice != null) choice.group = NormalizeStyleGroup(choice.group);
                return choice;
            }
            catch (Exception) { return null; }
        }

        private sealed class StylePicker
        {
            public GameObject window;
            public RectTransform rows;
            public List<StyleOption> options;
            public Action<StyleOption> select;
            public StyleChoice selectedChoice;
            public float availableWidth;
            public readonly Dictionary<string, bool> collapsed = new Dictionary<string, bool>();
        }

        private sealed class StylePreviewRequest
        {
            public string key;
            public string path;
            public BuildingSets family;
            public int index;
        }

        public static KeepStyleMod Instance;

        private readonly Dictionary<int, string> keepStyles = new Dictionary<int, string>();
        private readonly Dictionary<int, string> pendingStyles = new Dictionary<int, string>();
        private readonly Dictionary<int, string> constructionStyles = new Dictionary<int, string>();
        private readonly Dictionary<string, string> contextualConstructionStyles = new Dictionary<string, string>();
        private readonly Dictionary<int, string> lotContexts = new Dictionary<int, string>();
        private readonly Dictionary<string, bool> collapsedStyleGroups = new Dictionary<string, bool>();
        private readonly Dictionary<LotDesigner, ConstructionUi> constructionUIs = new Dictionary<LotDesigner, ConstructionUi>();
        private readonly Dictionary<Census, Toggle> keepToggles = new Dictionary<Census, Toggle>();
        private readonly HashSet<Census> placedKeepToggles = new HashSet<Census>();
        private readonly Dictionary<Census, Button> censusStyleButtons = new Dictionary<Census, Button>();
        private readonly Dictionary<Census, string> censusStyleTooltips = new Dictionary<Census, string>();
        private readonly Dictionary<LotUnit, int> appliedConstructionRevisions = new Dictionary<LotUnit, int>();
        private readonly HashSet<int> redesigningLots = new HashSet<int>();
        private readonly Dictionary<string, Sprite> stylePreviewCache = new Dictionary<string, Sprite>();
        private readonly Dictionary<string, List<Action<Sprite>>> stylePreviewCallbacks = new Dictionary<string, List<Action<Sprite>>>();
        private readonly Queue<StylePreviewRequest> stylePreviewQueue = new Queue<StylePreviewRequest>();
        private static Sprite roundedPreviewMask;
        private static Sprite selectedPreviewOutline;
        private static Sprite collapsedGroupArrow;
        private static Sprite expandedGroupArrow;

        private int constructionRevision;
        private StylePicker stylePicker;
        private bool stylePreviewQueueRunning;
        private static int contextFrame = -1;
        private static LotDesigner contextDesigner;
        private static string cachedContext;
        private static Button contextButton;
        private static bool contextZoningActive;
        private static RCI contextRci;
        private static ServiceType contextService;
        private static int contextIndustryFlags;
        private static readonly Dictionary<string, StyleOption> styleDisplayCache = new Dictionary<string, StyleOption>();
        private const string CollapsedGroupsPrefsKey = "KeepStyle.CollapsedStyleGroups";
        private const string LegacyCollapsedGroupsPrefsKey = "FixedStyle.CollapsedStyleGroups";
        private const string StyleGroupSettingsFileName = "style-groups.json";

        public override void OnLoad()
        {
            Instance = this;
            LoadCollapsedStyleGroupsFromPrefs();
            Harmony.PatchAll(typeof(KeepStyleMod).Assembly);
            SGModAPI.LotBuilt += OnLotBuilt;
            SGModAPI.LotRemoved += OnLotRemoved;
        }

        public override void OnSceneReady()
        {
            CleanupInjectedUi();
            contextFrame = -1;
            contextDesigner = null;
            contextButton = null;
            cachedContext = null;
            styleDisplayCache.Clear();
            keepStyles.Clear();
            pendingStyles.Clear();
            constructionStyles.Clear();
            contextualConstructionStyles.Clear();
            lotContexts.Clear();
            constructionUIs.Clear();
            keepToggles.Clear();
            placedKeepToggles.Clear();
            censusStyleButtons.Clear();
            censusStyleTooltips.Clear();
            appliedConstructionRevisions.Clear();
            redesigningLots.Clear();
            constructionRevision = 0;
            stylePicker = null;
        }

        private void CleanupInjectedUi()
        {
            foreach (ConstructionUi ui in constructionUIs.Values)
            {
                if (ui.colorDropdown != null) ui.colorDropdown.anchoredPosition = ui.colorAnchoredPosition;
                if (ui.colorCaption != null && ui.colorDropdown != null && !ui.colorCaption.IsChildOf(ui.colorDropdown))
                    ui.colorCaption.anchoredPosition = ui.captionAnchoredPosition;
                if (ui.button != null) UnityEngine.Object.Destroy(ui.button.gameObject);
            }

            foreach (Button button in censusStyleButtons.Values)
            {
                if (button != null) UnityEngine.Object.Destroy(button.gameObject);
            }
            foreach (Toggle toggle in keepToggles.Values)
            {
                if (toggle != null) UnityEngine.Object.Destroy(toggle.gameObject);
            }
            foreach (Census census in censusStyleButtons.Keys)
            {
                if (census != null && census.theme != null) census.theme.gameObject.SetActive(true);
            }
        }

        public override void OnLoadData(string folder)
        {
            string path = Path.Combine(folder, "styles.json");
            if (!File.Exists(path)) return;

            try
            {
                SaveData data = JsonUtility.FromJson<SaveData>(File.ReadAllText(path));
                if (data == null) return;
                LoadRules(data.keepStyles, keepStyles);
                LoadRules(data.pendingStyles, pendingStyles);
                LoadZoneStyles(data.constructionStyles, constructionStyles);
                if (data.constructionStyles != null)
                    foreach (ZoneStyleRule rule in data.constructionStyles)
                        if (rule != null && !string.IsNullOrEmpty(rule.context))
                            contextualConstructionStyles[rule.context] = rule.styleId ?? string.Empty;
                if (data.lotContexts != null)
                    foreach (LotContext rule in data.lotContexts)
                        if (rule != null && rule.lotIndex >= 0 && !string.IsNullOrEmpty(rule.context))
                            lotContexts[rule.lotIndex] = rule.context;
                LoadMissingGroupStates(data.styleGroups, collapsedStyleGroups);
            }
            catch (Exception exception)
            {
                LogError("Could not load styles.json: " + exception);
            }
        }

        public override void OnSave(string folder)
        {
            SaveData data = new SaveData
            {
                keepStyles = ToRules(keepStyles),
                pendingStyles = ToRules(pendingStyles),
                constructionStyles = ToZoneRules(constructionStyles),
                styleGroups = ToGroupStates(collapsedStyleGroups)
            };
            foreach (KeyValuePair<string, string> pair in contextualConstructionStyles)
                data.constructionStyles.Add(new ZoneStyleRule { context = pair.Key, styleId = pair.Value });
            foreach (KeyValuePair<int, string> pair in lotContexts)
                data.lotContexts.Add(new LotContext { lotIndex = pair.Key, context = pair.Value });
            File.WriteAllText(Path.Combine(folder, "styles.json"), JsonUtility.ToJson(data));
            SaveCollapsedStyleGroupsToFile();
        }

        private static void LoadRules(List<StyleRule> rules, Dictionary<int, string> target)
        {
            if (rules == null) return;
            foreach (StyleRule rule in rules)
            {
                if (rule != null && rule.lotIndex >= 0 && !string.IsNullOrEmpty(rule.styleId))
                    target[rule.lotIndex] = rule.styleId;
            }
        }

        private static List<StyleRule> ToRules(Dictionary<int, string> source)
        {
            List<StyleRule> result = new List<StyleRule>(source.Count);
            foreach (KeyValuePair<int, string> pair in source)
                result.Add(new StyleRule { lotIndex = pair.Key, styleId = pair.Value });
            return result;
        }

        private static void LoadZoneStyles(List<ZoneStyleRule> rules, Dictionary<int, string> target)
        {
            if (rules == null) return;
            foreach (ZoneStyleRule rule in rules)
            {
                if (rule != null && string.IsNullOrEmpty(rule.context) && !string.IsNullOrEmpty(rule.styleId))
                    target[rule.zoneType] = rule.styleId;
            }
        }

        private static List<ZoneStyleRule> ToZoneRules(Dictionary<int, string> source)
        {
            List<ZoneStyleRule> result = new List<ZoneStyleRule>(source.Count);
            foreach (KeyValuePair<int, string> pair in source)
                result.Add(new ZoneStyleRule { zoneType = pair.Key, styleId = pair.Value });
            return result;
        }

        private static void LoadGroupStates(List<GroupState> states, Dictionary<string, bool> target)
        {
            if (states == null) return;
            foreach (GroupState state in states)
            {
                if (state != null && !string.IsNullOrEmpty(state.group))
                    target[NormalizeStyleGroup(state.group)] = state.collapsed;
            }
        }

        private static void LoadMissingGroupStates(List<GroupState> states, Dictionary<string, bool> target)
        {
            if (states == null) return;
            foreach (GroupState state in states)
            {
                if (state == null || string.IsNullOrEmpty(state.group)) continue;
                string group = NormalizeStyleGroup(state.group);
                if (!target.ContainsKey(group)) target[group] = state.collapsed;
            }
        }

        private static List<GroupState> ToGroupStates(Dictionary<string, bool> source)
        {
            List<GroupState> result = new List<GroupState>(source.Count);
            foreach (KeyValuePair<string, bool> pair in source)
                result.Add(new GroupState { group = pair.Key, collapsed = pair.Value });
            return result;
        }

        private void LoadCollapsedStyleGroupsFromPrefs()
        {
            string path = Path.Combine(Application.persistentDataPath, "KeepStyle", StyleGroupSettingsFileName);
            if (File.Exists(path))
            {
                try
                {
                    StyleGroupSettings fileSettings = JsonUtility.FromJson<StyleGroupSettings>(File.ReadAllText(path));
                    if (fileSettings != null) LoadGroupStates(fileSettings.groups, collapsedStyleGroups);
                    return;
                }
                catch (Exception exception)
                {
                    LogWarning("Could not load style group settings file: " + exception.Message);
                }
            }

            bool migratedLegacySettings = false;
            string json = PlayerPrefs.GetString(CollapsedGroupsPrefsKey, string.Empty);
            if (string.IsNullOrEmpty(json)) json = PlayerPrefs.GetString(LegacyCollapsedGroupsPrefsKey, string.Empty);
            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    SaveData data = JsonUtility.FromJson<SaveData>(json);
                    if (data != null) LoadGroupStates(data.styleGroups, collapsedStyleGroups);
                    migratedLegacySettings = true;
                }
                catch (Exception exception)
                {
                    LogWarning("Could not load legacy collapsed style groups: " + exception.Message);
                }
            }
            if (migratedLegacySettings) SaveCollapsedStyleGroupsToFile();
        }

        private void SaveCollapsedStyleGroupsToFile()
        {
            string directory = Path.Combine(Application.persistentDataPath, "KeepStyle");
            string path = Path.Combine(directory, StyleGroupSettingsFileName);
            try
            {
                Directory.CreateDirectory(directory);
                StyleGroupSettings settings = new StyleGroupSettings { groups = ToGroupStates(collapsedStyleGroups) };
                File.WriteAllText(path, JsonUtility.ToJson(settings));
            }
            catch (Exception exception)
            {
                LogWarning("Could not save style group settings file: " + exception.Message);
            }
        }

        private void OnLotBuilt(LotUnit lot)
        {
            if (lot == null) return;
            int lotIndex = lot.data.lotIndex;
            if (!pendingStyles.TryGetValue(lotIndex, out string pendingStyle)) return;

            pendingStyles.Remove(lotIndex);
            if (TryGetCurrentStyleId(lot, out string actualStyle) && ChoiceMatchesStyle(pendingStyle, lot, actualStyle))
                keepStyles[lotIndex] = pendingStyle;
            else
                keepStyles.Remove(lotIndex);
        }

        private void OnLotRemoved(LotUnit lot)
        {
            if (lot == null) return;
            int lotIndex = lot.data.lotIndex;
            if (redesigningLots.Remove(lotIndex)) return;
            keepStyles.Remove(lotIndex);
            pendingStyles.Remove(lotIndex);
            lotContexts.Remove(lotIndex);
        }

        public void RemoveLotRules(LotUnit lot, bool keepForRedesign)
        {
            if (lot == null) return;
            int lotIndex = lot.data.lotIndex;
            if (keepForRedesign)
            {
                redesigningLots.Add(lotIndex);
                return;
            }
            redesigningLots.Remove(lotIndex);
            OnLotRemoved(lot);
        }

        public void RemoveProvisionalRule(LotUnit lot)
        {
            if (lot == null) return;
            pendingStyles.Remove(lot.data.lotIndex);
            lotContexts.Remove(lot.data.lotIndex);
            appliedConstructionRevisions.Remove(lot);
        }

        public bool IsConstructionMenuActive(LotDesigner designer)
        {
            if (designer == null || !designer.isActiveAndEnabled) return false;
            if (LotTool._ == null || LotTool._.lotDesigner != designer) return false;
            return Census._ == null || !Census._.gameObject.activeInHierarchy;
        }

        private static int ZoneType(RCI zone)
        {
            return Convert.ToInt32(zone);
        }

        private static string ConstructionContext(LotDesigner designer)
        {
            if (designer == null) return null;
            ToolManager manager = ToolManager._;
            Button selectedButton = manager == null ? null : manager.lastZoningButton;
            bool zoningActive = manager != null && manager.zoningParent != null && manager.zoningParent.activeInHierarchy;
            bool[] flags = LotDesigner.booleans;
            int industryFlags = 0;
            if (flags != null)
                for (int i = 4; i < flags.Length && i <= 11; i++)
                    if (i != 6 && flags[i]) industryFlags |= 1 << i;
            if (contextFrame >= 0 && contextDesigner == designer && contextButton == selectedButton &&
                contextZoningActive == zoningActive && contextRci == designer.selectedRCI &&
                contextService == designer.selectedService && contextIndustryFlags == industryFlags) return cachedContext;
            contextFrame = Time.frameCount;
            contextDesigner = designer;
            contextButton = selectedButton;
            contextZoningActive = zoningActive;
            contextRci = designer.selectedRCI;
            contextService = designer.selectedService;
            contextIndustryFlags = industryFlags;
            string context = null;
            if (zoningActive && selectedButton != null)
            {
                Transform current = selectedButton.transform;
                Transform root = manager.zoningParent.transform;
                if (current.IsChildOf(root))
                {
                    List<string> path = new List<string>();
                    while (current != null && current != root)
                    {
                        path.Add(current.name);
                        current = current.parent;
                    }
                    path.Reverse();
                    context = "zone:" + string.Join("/", path);
                }
            }
            if (designer.selectedRCI == RCI.S) return cachedContext = "service:" + Convert.ToInt32(designer.selectedService);
            if (context == null) context = "rci:" + ZoneType(designer.selectedRCI);
            if (designer.selectedRCI == RCI.I)
            {
                bool rural = flags != null && flags.Length > 7 && flags[7];
                int classes = flags == null || flags.Length <= 5 ? 0 : (flags[4] ? 1 : 0) | (flags[5] ? 2 : 0);
                context += ":industry:" + (rural ? "rural:" : "standard:") + classes;
                int extraFlags = industryFlags & ~((1 << 4) | (1 << 5) | (1 << 7));
                if (extraFlags != 0) context += ":flags:" + extraFlags;
            }
            return cachedContext = context;
        }

        private string GetConstructionStyle(RCI zone)
        {
            LotDesigner designer = LotTool._ == null ? null : LotTool._.lotDesigner;
            string context = designer != null && designer.selectedRCI == zone ? ConstructionContext(designer) : null;
            if (context != null)
            {
                if (contextualConstructionStyles.TryGetValue(context, out string contextual))
                    return string.IsNullOrEmpty(contextual) ? null : contextual;
                ToolManager manager = ToolManager._;
                if (manager != null && manager.zoningButtons != null && Array.IndexOf(manager.zoningButtons, manager.lastZoningButton) >= 0 &&
                    constructionStyles.TryGetValue(ZoneType(zone), out string legacy)) return legacy;
                return null;
            }
            constructionStyles.TryGetValue(ZoneType(zone), out string styleId);
            return styleId;
        }

        public void SetConstructionStyle(RCI zone, string styleId)
        {
            int zoneType = ZoneType(zone);
            if (string.Equals(GetConstructionStyle(zone), styleId, StringComparison.Ordinal)) return;
            LotDesigner designer = LotTool._ == null ? null : LotTool._.lotDesigner;
            string context = designer != null && designer.selectedRCI == zone ? ConstructionContext(designer) : null;
            if (context != null)
            {
                contextualConstructionStyles[context] = styleId ?? string.Empty;
            }
            else if (string.IsNullOrEmpty(styleId)) constructionStyles.Remove(zoneType);
            else constructionStyles[zoneType] = styleId;
            constructionRevision++;
        }

        public void RefreshConstructionUI(LotDesigner designer, LotUnit lot)
        {
            if (!constructionUIs.TryGetValue(designer, out ConstructionUi ui)) return;
            lot = GetConstructionStyleSource(designer, lot);
            if (lot == null) return;
            BuildingSets family;
            try { family = Assets._.GetBuildingSets(lot); }
            catch (Exception exception)
            {
                LogWarning("Could not find building family for construction style list: " + exception.Message);
                return;
            }

            int zoneType = ZoneType(designer.selectedRCI);
            if (ui.family != family)
            {
                ui.family = family;
                if (!TryGetStyleOptions(lot, ui.ids, ui.labels, ui.groups)) return;
            }

            string selectedStyleId = GetConstructionStyle(designer.selectedRCI);
            ui.zoneType = zoneType;

            UpdateConstructionLayout(designer, ui);
            if (!string.Equals(ui.displayedChoice, selectedStyleId, StringComparison.Ordinal))
            {
                ui.displayedChoice = selectedStyleId;
                ui.decodedChoice = DecodeChoice(selectedStyleId);
            }
            StyleChoice selectedChoice = ui.decodedChoice;
            int selectedStyle = selectedChoice == null ? -1 : ui.ids.IndexOf(selectedChoice.id);
            string caption = selectedChoice != null && selectedChoice.entireGroup ? selectedChoice.group + " / All the Group" :
                selectedStyle >= 0 ? ui.labels[selectedStyle] :
                selectedChoice != null ? (selectedChoice.group ?? FindGroupForStyle(selectedChoice.id) ?? selectedChoice.id) + " / random" : "Default";
            SetButtonText(ui.button, caption);
            if (ui.tooltip == null || ui.tooltipFamily != family || !string.Equals(ui.tooltipChoice, selectedStyleId, StringComparison.Ordinal))
            {
                ui.tooltipFamily = family;
                ui.tooltipChoice = selectedStyleId;
                if (selectedChoice == null) ui.tooltip = "Default";
                else if (selectedChoice.entireGroup) ui.tooltip = selectedChoice.group;
                else if (selectedStyle >= 0)
                    ui.tooltip = FormatStyleTooltip(ui.labels[selectedStyle], ui.groups[selectedStyle]);
                else
                {
                    StyleOption savedStyle = FindStyleDisplay(selectedChoice.id);
                    ui.tooltip = FormatStyleTooltip(savedStyle?.label ?? selectedChoice.id,
                        selectedChoice.group ?? savedStyle?.group);
                }
            }
        }

        public void EnsureConstructionUI(LotDesigner designer)
        {
            if (designer == null || constructionUIs.ContainsKey(designer) || SGModUIResources._ == null || designer.colorDropdown == null)
                return;

            RectTransform target = designer.colorDropdown.GetComponent<RectTransform>();
            RectTransform parent = target.parent as RectTransform;
            if (parent != null && parent.name == "Keep Style Construction Layout")
                parent = parent.parent as RectTransform;
            if (parent == null) return;
            RemoveStaleConstructionArtifacts(parent, target);

            ConstructionUi ui = new ConstructionUi();
            float rowHeight = Mathf.Max(64, target.rect.height);
            ui.button = SGModUIResources._.CreateButton(parent, "Default", 0, 0, target.rect.width, rowHeight, () => OpenConstructionStylePicker(designer));
            ui.button.name = "Keep Style Button";
            SetButtonText(ui.button, "Default");
            ToolTipTrigger constructionTooltip = ui.button.gameObject.AddComponent<ToolTipTrigger>();
            constructionTooltip.tooltipID = -2;
            constructionTooltip.targetRect = ui.button.GetComponent<RectTransform>();
            constructionTooltip.detail = () => ui.tooltip ?? "Default";
            ui.colorDropdown = target;
            ui.colorPosition = TopLeftPosition(target);
            ui.colorAnchoredPosition = target.anchoredPosition;
            ui.colorCaption = designer.paletteCaption as RectTransform;
            if (ui.colorCaption != null) { ui.captionPosition = TopLeftPosition(ui.colorCaption); ui.captionAnchoredPosition = ui.colorCaption.anchoredPosition; }
            constructionUIs[designer] = ui;
            UpdateConstructionLayout(designer, ui);
        }

        private static void RemoveStaleConstructionArtifacts(RectTransform parent, RectTransform target)
        {
            RectTransform[] layouts = parent.GetComponentsInChildren<RectTransform>(true);
            foreach (RectTransform layout in layouts)
            {
                if (layout == parent || layout.name != "Keep Style Construction Layout") continue;
                if (target != null && target.IsChildOf(layout)) target.SetParent(parent, worldPositionStays: true);
                Button[] buttons = layout.GetComponentsInChildren<Button>(true);
                foreach (Button button in buttons)
                {
                    if (button != null && button.name == "Keep Style Button")
                    {
                        button.gameObject.SetActive(false);
                        UnityEngine.Object.Destroy(button.gameObject);
                    }
                }
                UnityEngine.Object.Destroy(layout.gameObject);
            }

            Button[] directButtons = parent.GetComponentsInChildren<Button>(true);
            foreach (Button button in directButtons)
            {
                if (button != null && button.name == "Keep Style Button")
                {
                    button.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(button.gameObject);
                }
            }
        }

        public void EnsureCensusUI(Census census)
        {
            if (census == null || SGModUIResources._ == null || census.theme == null || census.architect == null)
                return;

            RectTransform style = census.theme.GetComponent<RectTransform>();
            if (style == null) return;
            RectTransform parent = style.parent as RectTransform;
            if (parent == null) return;

            if (!censusStyleButtons.ContainsKey(census))
            {
                Button button = SGModUIResources._.CreateButton(parent, "Default", 0, 0, style.rect.width, style.rect.height, () => OpenCensusStylePicker(census));
                button.name = "Keep Style Lot Button";
                SetButtonText(button, "Default");
                ToolTipTrigger lotTooltip = button.gameObject.AddComponent<ToolTipTrigger>();
                lotTooltip.tooltipID = -2;
                lotTooltip.targetRect = button.GetComponent<RectTransform>();
                lotTooltip.detail = () => censusStyleTooltips.TryGetValue(census, out string text) ? text : "Default";
                PlaceAt(button.GetComponent<RectTransform>(), TopLeftPosition(style), style.rect.width, style.rect.height);
                censusStyleButtons[census] = button;
                census.theme.gameObject.SetActive(false);
            }

            if (!keepToggles.ContainsKey(census) && census.colorPalette != null)
            {
                RectTransform anchor = census.colorPalette.GetComponent<RectTransform>();
                RectTransform toggleParent = anchor == null ? null : anchor.parent as RectTransform;
                if (anchor != null && toggleParent != null)
                {
                    Toggle toggle = SGModUIResources._.CreateToggle(toggleParent, "Keep style", false, 0, 0, anchor.rect.width, value => SetKeepStyle(census, value));
                    toggle.name = "Keep Style Keep Toggle";
                    keepToggles[census] = toggle;
                }
            }
            EnsureCensusRightLayout(census);
            if (keepToggles.TryGetValue(census, out Toggle created) && created.name == "Keep Style Keep Toggle" && placedKeepToggles.Contains(census))
            {
                created.name = "Keep Style Keep Toggle (placed)";
            }
        }

        private void EnsureCensusRightLayout(Census census)
        {
            if (census != null && placedKeepToggles.Contains(census)) return;
            if (census == null || !keepToggles.TryGetValue(census, out Toggle toggle) || census.colorPalette == null || census.alternateButtonImage == null)
                return;

            RectTransform anchor = census.alternateButtonImage.GetComponent<RectTransform>();
            RectTransform control = toggle.GetComponent<RectTransform>();
            RectTransform palette = census.colorPalette.GetComponent<RectTransform>();
            RectTransform parent = control == null ? null : control.parent as RectTransform;
            if (anchor == null || parent == null || palette == null) return;
            Vector3[] corners = new Vector3[4];
            anchor.GetWorldCorners(corners);
            Vector2 below = ParentTopLeftPosition(parent, corners[0]);
            palette.GetWorldCorners(corners);
            Vector2 left = ParentTopLeftPosition(parent, corners[0]);
            RectTransform mark = toggle.targetGraphic == null ? null : toggle.targetGraphic.rectTransform;
            float markWidth = mark == null ? 56 : mark.rect.width * Mathf.Abs(mark.lossyScale.x / parent.lossyScale.x);
            float markHeight = mark == null ? 56 : mark.rect.height * Mathf.Abs(mark.lossyScale.y / parent.lossyScale.y);
            SGModUIResources.Place(control, left.x - 0.5f * markWidth, below.y + 4, palette.rect.width, 48);
            placedKeepToggles.Add(census);
        }

        private void UpdateConstructionLayout(LotDesigner designer, ConstructionUi ui)
        {
            if (designer == null || ui == null || ui.layoutConfigured || ui.button == null || designer.colorDropdown == null) return;
            RectTransform target = designer.colorDropdown.GetComponent<RectTransform>();
            if (target == null || target.rect.width <= 0 || target.rect.height <= 0) return;
            float rowHeight = Mathf.Max(64, target.rect.height);
            target.anchoredPosition = ui.colorAnchoredPosition + Vector2.down * (rowHeight * 0.5f);
            if (ui.colorCaption != null && !ui.colorCaption.IsChildOf(target))
                ui.colorCaption.anchoredPosition = ui.captionAnchoredPosition + Vector2.down * (rowHeight * 0.5f);
            PlaceAt(ui.button.GetComponent<RectTransform>(), new Vector2(ui.colorPosition.x, ui.colorPosition.y - 8 - rowHeight * 0.5f), target.rect.width, rowHeight);
            ui.layoutConfigured = true;
        }

        private static LotUnit GetConstructionStyleSource(LotDesigner designer, LotUnit lot)
        {
            if (designer == null || LotTool._ == null || LotTool._.lotDesigner != designer) return null;

            lot = AccessTools.Field(typeof(LotTool), "lotUnitPreview")?.GetValue(LotTool._) as LotUnit;
            if (lot == null || lot.data == null) return null;

            EstateType estate = designer.selectedRCI == RCI.S
                ? EstateUtils.GetEstatTypeFromServiceType(designer.selectedService)
                : EstateUtils.GetDefaultEstate(designer.selectedRCI);
            if (designer.selectedRCI == RCI.I && LotDesigner.booleans != null && LotDesigner.booleans.Length > 5 &&
                !LotDesigner.booleans[4] && LotDesigner.booleans[5])
                estate = EstateType.AI;
            lot.data.estate = (byte)estate;
            lot.data.service = (byte)designer.selectedService;
            lot.data.floorsReal = (byte)Mathf.Max(1, designer.maxFloorReal);
            return lot;
        }

        private void OpenConstructionStylePicker(LotDesigner designer)
        {
            if (!constructionUIs.TryGetValue(designer, out ConstructionUi ui)) return;
            List<StyleOption> options = new List<StyleOption>
            {
                new StyleOption { label = "Default", group = "Default" }
            };
            for (int i = 0; i < ui.ids.Count; i++)
            {
                options.Add(new StyleOption
                {
                    id = ui.ids[i],
                    label = ui.labels[i],
                    group = ui.groups[i],
                    index = i,
                    family = ui.family
                });
            }

            OpenStylePicker("Building style", options, option =>
            {
                SetConstructionStyle(designer.selectedRCI, option.id == null && !option.entireGroup ? null : EncodeChoice(option.id, option.group, option.entireGroup));
                RefreshConstructionUI(designer, null);
            }, DecodeChoice(GetConstructionStyle(designer.selectedRCI)));
        }

        private void OpenCensusStylePicker(Census census)
        {
            LotUnit lot = GetCurrentLot(census);
            if (lot == null || !TryGetStyleOptions(lot, out List<StyleOption> options)) return;

            Dictionary<string, string> idsByDisplayKey = new Dictionary<string, string>();
            Dictionary<string, int> indexesByDisplayKey = new Dictionary<string, int>();
            foreach (StyleOption style in options)
            {
                string key = StyleDisplayKey(style.group, style.label);
                idsByDisplayKey[key] = style.id;
                indexesByDisplayKey[key] = style.index;
            }

            string currentChoice = keepStyles.TryGetValue(lot.data.lotIndex, out string storedChoice)
                ? storedChoice
                : (TryGetCurrentStyleId(lot, out string currentStyleId) ? ChoiceForStyle(lot, currentStyleId) : null);
            OpenStylePicker("Lot style", options, option =>
            {
                StyleOption selected = option;
                if (option.entireGroup)
                {
                    List<StyleOption> groupStyles = new List<StyleOption>();
                    foreach (StyleOption candidate in options)
                        if (candidate.group == option.group && candidate.index >= 0) groupStyles.Add(candidate);
                    if (groupStyles.Count == 0) return;
                    selected = groupStyles[UnityEngine.Random.Range(0, groupStyles.Count)];
                }

                string displayKey = StyleDisplayKey(selected.group, selected.label);
                if (!idsByDisplayKey.TryGetValue(displayKey, out string selectedId) ||
                    !indexesByDisplayKey.TryGetValue(displayKey, out int index) || index < 0 || index >= options.Count)
                    return;
                BuildingSets family = Assets._.GetBuildingSets(lot);
                if (index >= family.lod0Sets.Length || SGModBuilding.GetID(family, index) != selectedId) return;

                if (lot.data.set == null || lot.data.set.Length == 0) return;
                lot.data.set[0] = (byte)index;
                lot.data.buildingSetID = selectedId;
                World._.StartCoroutine(census.RebuildBuildingMesh(lot));
                if (option.entireGroup || keepStyles.ContainsKey(lot.data.lotIndex))
                    keepStyles[lot.data.lotIndex] = EncodeChoice(selectedId, selected.group, option.entireGroup);
                RefreshCensusUI(census);
            }, DecodeChoice(currentChoice));
        }

        private static string StyleDisplayKey(string group, string styleName)
        {
            return (group ?? string.Empty) + "\u001f" + (styleName ?? string.Empty);
        }

        private void OpenStylePicker(string title, List<StyleOption> options, Action<StyleOption> select, StyleChoice selectedChoice = null)
        {
            CloseStylePicker();

            StylePicker picker = new StylePicker
            {
                options = options,
                select = select,
                selectedChoice = selectedChoice
            };
            RectTransform screen = SGModUIResources._.parent;
            float windowWidth = screen == null || screen.rect.width < 1200 ? 1800 : Mathf.Min(1800, screen.rect.width - 96);
            float windowHeight = screen == null || screen.rect.height < 1200 ? 2160 : screen.rect.height;
            RectTransform content;
            RectTransform window = SGModUIResources._.CreateWindow(title, windowWidth, windowHeight, out content, () =>
            {
                if (ReferenceEquals(stylePicker, picker)) stylePicker = null;
            });
            picker.window = window.gameObject;
            SGModUIResources._.CreateScrollList(content, 0, 80, windowWidth - 96, windowHeight - 248, out picker.rows);
            picker.availableWidth = windowWidth - 96;
            stylePicker = picker;
            bool addedGroupDefaults = false;
            foreach (StyleOption option in options)
            {
                if (option.id == null && !option.entireGroup) continue;
                if (picker.collapsed.ContainsKey(option.group)) continue;
                if (!collapsedStyleGroups.TryGetValue(option.group, out bool collapsed))
                {
                    collapsed = true;
                    collapsedStyleGroups[option.group] = collapsed;
                    addedGroupDefaults = true;
                }
                picker.collapsed[option.group] = collapsed;
            }
            if (addedGroupDefaults) SaveCollapsedStyleGroupsToFile();
            bool hasDefault = options.Exists(option => option.id == null && !option.entireGroup);
            float toolbarOffset = 0;
            if (hasDefault)
            {
                SGModUIResources._.CreateButton(content, "Default", 0, 0, 260, 64, () =>
                {
                    picker.select?.Invoke(new StyleOption { label = "Default", group = "Default" });
                    CloseStylePicker();
                });
                toolbarOffset = 280;
            }
            Button collapseAll = SGModUIResources._.CreateButton(content, "Collapse all", toolbarOffset, 0, 300, 64, () => SetAllStyleGroups(picker, true));
            Button expandAll = SGModUIResources._.CreateButton(content, "Expand all", toolbarOffset + 320, 0, 300, 64, () => SetAllStyleGroups(picker, false));
            collapseAll.name = "Keep Style Collapse All";
            expandAll.name = "Keep Style Expand All";
            RebuildStylePicker(picker);
        }

        private void SetAllStyleGroups(StylePicker picker, bool collapsed)
        {
            if (picker == null) return;
            foreach (StyleOption option in picker.options)
            {
                if (option.id == null && !option.entireGroup) continue;
                picker.collapsed[option.group] = collapsed;
                collapsedStyleGroups[option.group] = collapsed;
            }
            SaveCollapsedStyleGroupsToFile();
            RebuildStylePicker(picker);
        }

        private void RebuildStylePicker(StylePicker picker)
        {
            if (picker == null || picker.rows == null) return;
            for (int i = picker.rows.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(picker.rows.GetChild(i).gameObject);

            List<string> groupOrder = new List<string>();
            foreach (StyleOption option in picker.options)
            {
                if (option.id == null && !option.entireGroup) continue;
                if (!groupOrder.Contains(option.group)) groupOrder.Add(option.group);
            }

            RectTransform selectedGroupRow = null;
            foreach (string group in groupOrder)
            {
                bool collapsed = picker.collapsed.TryGetValue(group, out bool isCollapsed) && isCollapsed;
                RectTransform groupRow = SGModUIResources.AddRow(picker.rows, 64);
                bool selectedGroup = picker.selectedChoice != null && picker.selectedChoice.entireGroup && picker.selectedChoice.group == group;
                UnityEngine.Events.UnityAction toggleGroup = () =>
                {
                    picker.collapsed[group] = !collapsed;
                    collapsedStyleGroups[group] = !collapsed;
                    SaveCollapsedStyleGroupsToFile();
                    RebuildStylePicker(picker);
                };
                CreateGroupHeader(groupRow);
                CreateDisclosureButton(groupRow, collapsed, toggleGroup);
                TextMeshProUGUI groupLabel = SGModUIResources._.CreateLabel(groupRow, group, 0, 0, 0, 64, 36);
                groupLabel.fontStyle = FontStyles.Bold;
                groupLabel.color = Color.white;
                groupLabel.raycastTarget = true;
                LayoutElement labelLayout = groupLabel.gameObject.AddComponent<LayoutElement>();
                labelLayout.minWidth = 0;
                labelLayout.preferredHeight = 64;
                labelLayout.flexibleWidth = 1;
                Button labelButton = groupLabel.gameObject.AddComponent<Button>();
                labelButton.targetGraphic = groupLabel;
                labelButton.transition = Selectable.Transition.None;
                labelButton.navigation = new Navigation { mode = Navigation.Mode.None };
                labelButton.onClick.AddListener(toggleGroup);

                if (picker.options.Exists(option => option.group == group && option.id != null))
                {
                    Button allGroup = SGModUIResources._.CreateButton(groupRow, "All the Group", 0, 4, 260, 56, () =>
                    {
                        picker.select?.Invoke(new StyleOption { group = group, entireGroup = true });
                        CloseStylePicker();
                    });
                    LayoutElement allLayout = allGroup.gameObject.AddComponent<LayoutElement>();
                    allLayout.minWidth = 260;
                    allLayout.preferredWidth = 260;
                    allLayout.minHeight = 56;
                    allLayout.preferredHeight = 56;
                    allGroup.transition = Selectable.Transition.None;
                    if (allGroup.targetGraphic != null)
                    {
                        allGroup.targetGraphic.color = new Color(1f, 1f, 1f, 0f);
                    }
                }
                if (selectedGroup) selectedGroupRow = groupRow;

                if (collapsed) continue;
                List<StyleOption> groupStyles = picker.options.FindAll(option => option.group == group);
                const float tileSize = 280f;
                const float previewSize = 256f;
                const float tileGap = 12f;
                int columns = Mathf.Max(1, Mathf.FloorToInt((picker.availableWidth - 16f + tileGap) / (tileSize + tileGap)));
                for (int start = 0; start < groupStyles.Count; start += columns)
                {
                    RectTransform iconRow = SGModUIResources.AddRow(picker.rows, tileSize + tileGap);
                    int end = Mathf.Min(groupStyles.Count, start + columns);
                    for (int item = start; item < end; item++)
                    {
                        StyleOption selected = groupStyles[item];
                        float x = 8f + (item - start) * (tileSize + tileGap);
                        Button styleButton = SGModUIResources._.CreateButton(iconRow, "", x, 4, tileSize, tileSize, () =>
                        {
                            picker.select?.Invoke(selected);
                            CloseStylePicker();
                        }, 18f);
                        styleButton.name = "Keep Style Preview " + selected.label;
                        Image buttonGraphic = styleButton.GetComponent<Image>();
                        if (buttonGraphic != null)
                        {
                            buttonGraphic.color = new Color(1f, 1f, 1f, 0f);
                            styleButton.targetGraphic = null;
                        }
                        TMP_Text styleText = styleButton.GetComponentInChildren<TMP_Text>(true);
                        if (styleText != null) styleText.text = selected.id == null ? "Default" : string.Empty;
                        bool isSelected = IsSelectedStyle(picker.selectedChoice, selected);

                        ToolTipTrigger tooltip = styleButton.gameObject.AddComponent<ToolTipTrigger>();
                        tooltip.tooltipID = -2;
                        tooltip.targetRect = styleButton.GetComponent<RectTransform>();
                        tooltip.detail = () => string.IsNullOrEmpty(selected.group)
                            ? selected.label
                            : selected.label + "\nGroup: " + selected.group;

                        if (!string.IsNullOrEmpty(selected.id))
                        {
                            Image maskImage = SGModUIResources._.CreateImage(iconRow, GetRoundedPreviewMask(), x + 12f, 12f, previewSize, previewSize);
                            maskImage.name = "Keep Style Rounded Preview Mask " + selected.label;
                            Mask mask = maskImage.gameObject.AddComponent<Mask>();
                            mask.showMaskGraphic = false;
                            GameObject previewObject = new GameObject("Keep Style Preview Image " + selected.label, typeof(RectTransform), typeof(Image));
                            previewObject.transform.SetParent(maskImage.transform, false);
                            RectTransform previewRect = previewObject.GetComponent<RectTransform>();
                            previewRect.anchorMin = Vector2.zero;
                            previewRect.anchorMax = Vector2.one;
                            previewRect.offsetMin = Vector2.zero;
                            previewRect.offsetMax = Vector2.zero;
                            Image preview = previewObject.GetComponent<Image>();
                            preview.raycastTarget = false;
                            RequestStylePreview(selected, sprite =>
                            {
                                if (preview == null || sprite == null) return;
                                preview.sprite = sprite;
                                preview.color = Color.white;
                                preview.preserveAspect = true;
                            });
                            if (isSelected) AddPickerOutline(iconRow, x + 8f, 8f, tileSize - 16f, tileSize - 16f);
                        }
                        else if (isSelected) AddPickerOutline(iconRow, x + 8f, 8f, tileSize - 16f, tileSize - 16f);
                    }
                }
            }
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(picker.rows);
            if (selectedGroupRow != null) AddPanelOutline(selectedGroupRow);
        }

        private static bool IsSelectedStyle(StyleChoice choice, StyleOption option)
        {
            if (choice == null) return option.id == null && !option.entireGroup;
            if (choice.entireGroup) return option.entireGroup && choice.group == option.group;
            if (option.id == null) return string.IsNullOrEmpty(choice.id) && string.IsNullOrEmpty(choice.group);
            return !string.IsNullOrEmpty(choice.id) && choice.id == option.id;
        }

        private static Sprite GetRoundedPreviewMask()
        {
            if (roundedPreviewMask != null) return roundedPreviewMask;
            Texture2D texture = new Texture2D(256, 256, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            const float radius = 28f;
            for (int y = 0; y < 256; y++)
            for (int x = 0; x < 256; x++)
            {
                float dx = Mathf.Max(Mathf.Max(radius - x, 0), x - (255f - radius));
                float dy = Mathf.Max(Mathf.Max(radius - y, 0), y - (255f - radius));
                bool insideCorner = dx == 0 || dy == 0 || dx * dx + dy * dy <= radius * radius;
                texture.SetPixel(x, y, insideCorner ? Color.white : Color.clear);
            }
            texture.Apply();
            roundedPreviewMask = Sprite.Create(texture, new Rect(0, 0, 256, 256), new Vector2(.5f, .5f), 100f);
            roundedPreviewMask.hideFlags = HideFlags.HideAndDontSave;
            return roundedPreviewMask;
        }

        private static Sprite GetSelectedPreviewOutline()
        {
            if (selectedPreviewOutline != null) return selectedPreviewOutline;
            Texture2D texture = new Texture2D(256, 256, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            Color[] transparentPixels = new Color[256 * 256];
            texture.SetPixels(transparentPixels);
            Color gold = new Color(1f, .72f, .28f, .98f);
            const int inset = 5;
            const int thickness = 3;
            const int dash = 11;
            const int gap = 7;
            for (int axis = 0; axis < 256; axis++)
            {
                if ((axis % (dash + gap)) >= dash) continue;
                for (int offset = 0; offset < thickness; offset++)
                {
                    texture.SetPixel(axis, inset + offset, gold);
                    texture.SetPixel(axis, 255 - inset - offset, gold);
                    texture.SetPixel(inset + offset, axis, gold);
                    texture.SetPixel(255 - inset - offset, axis, gold);
                }
            }
            texture.Apply();
            selectedPreviewOutline = Sprite.Create(texture, new Rect(0, 0, 256, 256), new Vector2(.5f, .5f), 100f);
            selectedPreviewOutline.hideFlags = HideFlags.HideAndDontSave;
            return selectedPreviewOutline;
        }

        private static void AddPickerOutline(RectTransform parent, float x, float y, float width, float height)
        {
            Image outline = SGModUIResources._.CreateImage(parent, GetSelectedPreviewOutline(), x, y, width, height);
            outline.name = "Keep Style Selected Dashed Gold Outline";
            outline.raycastTarget = false;
            outline.preserveAspect = false;
        }

        private static void AddPanelOutline(RectTransform panel)
        {
            if (panel == null) return;
            float panelWidth = panel.rect.width;
            float panelHeight = panel.rect.height;
            if (panelWidth < 1 && panel.parent is RectTransform parent) panelWidth = parent.rect.width;
            if (panelHeight < 1) panelHeight = 64;
            int width = Mathf.Max(1, Mathf.RoundToInt(panelWidth));
            int height = Mathf.Max(1, Mathf.RoundToInt(panelHeight));
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.SetPixels(new Color[width * height]);
            Color gold = new Color(1f, .72f, .28f, .98f);
            const int inset = 2;
            const int thickness = 2;
            const int dash = 10;
            const int gap = 8;
            for (int x = inset; x < width - inset; x++)
            {
                if ((x - inset) % (dash + gap) >= dash) continue;
                for (int line = 0; line < thickness; line++)
                {
                    texture.SetPixel(x, inset + line, gold);
                    texture.SetPixel(x, height - inset - 1 - line, gold);
                }
            }
            for (int y = inset; y < height - inset; y++)
            {
                if ((y - inset) % (dash + gap) >= dash) continue;
                for (int line = 0; line < thickness; line++)
                {
                    texture.SetPixel(inset + line, y, gold);
                    texture.SetPixel(width - inset - 1 - line, y, gold);
                }
            }
            texture.Apply();
            Sprite frame = Sprite.Create(texture, new Rect(0, 0, width, height), new Vector2(.5f, .5f), 100f);
            frame.hideFlags = HideFlags.HideAndDontSave;

            GameObject borderObject = new GameObject("Keep Style Selected Group Frame", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(LayoutElement));
            borderObject.transform.SetParent(panel, false);
            RectTransform borderRect = borderObject.GetComponent<RectTransform>();
            borderRect.anchorMin = Vector2.zero;
            borderRect.anchorMax = Vector2.one;
            borderRect.offsetMin = Vector2.zero;
            borderRect.offsetMax = Vector2.zero;
            borderObject.GetComponent<LayoutElement>().ignoreLayout = true;
            Image border = borderObject.GetComponent<Image>();
            border.sprite = frame;
            border.color = Color.white;
            border.preserveAspect = false;
            border.raycastTarget = false;
        }

        private static void CreateDisclosureButton(RectTransform parent, bool collapsed, UnityEngine.Events.UnityAction onClick)
        {
            GameObject arrowObject = new GameObject("Keep Style Group Disclosure", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
            arrowObject.transform.SetParent(parent, false);
            LayoutElement layout = arrowObject.AddComponent<LayoutElement>();
            layout.minWidth = 44;
            layout.preferredWidth = 44;
            layout.minHeight = 44;
            layout.preferredHeight = 44;

            Image image = arrowObject.GetComponent<Image>();
            image.sprite = GetGroupArrow(collapsed);
            image.color = ColorManager._.lightWhiteSG;
            image.preserveAspect = true;

            Button button = arrowObject.GetComponent<Button>();
            button.targetGraphic = image;
            button.transition = Selectable.Transition.None;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(onClick);
        }

        private static Sprite GetGroupArrow(bool collapsed)
        {
            if (collapsed && collapsedGroupArrow != null) return collapsedGroupArrow;
            if (!collapsed && expandedGroupArrow != null) return expandedGroupArrow;

            Texture2D texture = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.SetPixels(new Color[32 * 32]);
            Vector2 a = collapsed ? new Vector2(10, 7) : new Vector2(7, 21);
            Vector2 b = collapsed ? new Vector2(10, 25) : new Vector2(25, 21);
            Vector2 c = collapsed ? new Vector2(23, 16) : new Vector2(16, 8);
            Color arrowColor = new Color(1f, .72f, .28f, 1f);
            for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
            {
                Vector2 p = new Vector2(x + .5f, y + .5f);
                float d1 = Cross(b - a, p - a);
                float d2 = Cross(c - b, p - b);
                float d3 = Cross(a - c, p - c);
                if ((d1 >= 0 && d2 >= 0 && d3 >= 0) || (d1 <= 0 && d2 <= 0 && d3 <= 0))
                    texture.SetPixel(x, y, arrowColor);
            }
            texture.Apply();
            Sprite sprite = Sprite.Create(texture, new Rect(0, 0, 32, 32), new Vector2(.5f, .5f), 100f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            if (collapsed) collapsedGroupArrow = sprite;
            else expandedGroupArrow = sprite;
            return sprite;
        }

        private static float Cross(Vector2 a, Vector2 b)
        {
            return a.x * b.y - a.y * b.x;
        }

        private void RequestStylePreview(StyleOption option, Action<Sprite> ready)
        {
            if (option == null || string.IsNullOrEmpty(option.id) || ready == null) return;
            BuildingSets family = option.family;
            if (family == null)
            {
                ready(null);
                return;
            }

            string version = StyleModVersion(option.id);
            string key = SGModBuilding.FamilyKey(family) + "|" + option.id + "|" + version;
            if (stylePreviewCache.TryGetValue(key, out Sprite cached) && cached != null)
            {
                ready(cached);
                return;
            }

            string settingsRoot = string.IsNullOrEmpty(SettingsFolder)
                ? Path.Combine(Application.persistentDataPath, "KeepStyle")
                : SettingsFolder;
            string folder = Path.Combine(settingsRoot, "style-previews");
            string path = Path.Combine(folder, Uri.EscapeDataString(key) + ".png");
            if (File.Exists(path))
            {
                try
                {
                    Sprite saved = SGModAPI.LoadSprite(path);
                    if (saved != null)
                    {
                        stylePreviewCache[key] = saved;
                        ready(saved);
                        return;
                    }
                }
                catch (Exception) { }
            }

            if (stylePreviewCallbacks.TryGetValue(key, out List<Action<Sprite>> callbacks))
            {
                callbacks.Add(ready);
                return;
            }

            UIPreviewGenerator generator = UIPreviewGenerator._;
            if (generator == null)
            {
                ready(null);
                return;
            }

            stylePreviewCallbacks[key] = new List<Action<Sprite>> { ready };
            stylePreviewQueue.Enqueue(new StylePreviewRequest { key = key, path = path, family = family, index = option.index });
            if (!stylePreviewQueueRunning)
            {
                stylePreviewQueueRunning = true;
                generator.StartCoroutine(GenerateStylePreviews());
            }
        }

        private IEnumerator GenerateStylePreviews()
        {
            while (stylePreviewQueue.Count > 0)
            {
                StylePreviewRequest request = stylePreviewQueue.Dequeue();
                Sprite sprite = null;
                SGModPreview preview = null;
                try
                {
                    SGModItem item = new SGModItem { name = "Keep Style Preview", category = "building" };
                    item.Set("family", SGModBuilding.FamilyKey(request.family));
                    item.Set("template", request.index.ToString(CultureInfo.InvariantCulture));
                    if (!new SGModBuildingCategory().Preview(item, Mod, out preview, out string error))
                        preview = null;
                }
                catch (Exception)
                {
                    preview = null;
                }

                if (preview != null)
                {
                    if (preview.mesh != null && preview.material != null)
                    {
                        UIPreviewGenerator generator = UIPreviewGenerator._;
                        if (generator != null)
                        {
                            yield return generator.CapturePreviewCoroutine(preview.mesh, preview.material, 256, 3f, captured => sprite = captured,
                                preview.rotationY, 0f, null, preview.glass, 0f);
                        }
                    }
                    preview.Dispose();
                }

                if (sprite != null)
                {
                    stylePreviewCache[request.key] = sprite;
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(request.path));
                        File.WriteAllBytes(request.path, sprite.texture.EncodeToPNG());
                    }
                    catch (Exception) { }
                }
                CompleteStylePreview(request.key, sprite);
                yield return null;
            }
            stylePreviewQueueRunning = false;
        }

        private void CompleteStylePreview(string key, Sprite sprite)
        {
            if (!stylePreviewCallbacks.TryGetValue(key, out List<Action<Sprite>> callbacks)) return;
            stylePreviewCallbacks.Remove(key);
            foreach (Action<Sprite> callback in callbacks)
            {
                try { callback?.Invoke(sprite); }
                catch (Exception) { }
            }
        }

        private static string StyleModVersion(string styleId)
        {
            int separator = styleId.IndexOf('/');
            if (separator <= 0) return "0";
            string modId = styleId.Substring(0, separator);
            SGMod mod = SGModManager.Mods.Find(candidate => candidate.manifest != null && candidate.manifest.id == modId);
            return mod?.manifest?.version ?? "0";
        }

        private static void CreateGroupHeader(RectTransform row)
        {
            Image background = row.gameObject.AddComponent<Image>();
            background.color = new Color(0.08f, 0.16f, 0.18f, 0.92f);
            background.raycastTarget = false;
            HorizontalLayoutGroup layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(10, 10, 0, 0);
            layout.spacing = 8;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
        }

        private void CloseStylePicker()
        {
            if (stylePicker?.window != null)
                SGModUIResources.CloseWindow(stylePicker.window);
            stylePicker = null;
        }

        private static void SetButtonText(Button button, string text)
        {
            if (button == null) return;
            TMP_Text caption = button.GetComponentInChildren<TMP_Text>(true);
            if (caption != null)
            {
                if (caption.text != text) caption.text = text;
                if (caption.fontSize != 26) caption.fontSize = 26;
            }
        }

        private void SetKeepStyle(Census census, bool value)
        {
            LotUnit lot = GetCurrentLot(census);
            if (lot == null) return;
            if (!value)
            {
                keepStyles.Remove(lot.data.lotIndex);
                return;
            }

            if (TryGetCurrentStyleId(lot, out string styleId)) keepStyles[lot.data.lotIndex] = ChoiceForStyle(lot, styleId);
        }

        public void RefreshCensusUI(Census census)
        {
            EnsureCensusUI(census);
            LotUnit lot = GetCurrentLot(census);
            if (lot == null) return;

            if (censusStyleButtons.TryGetValue(census, out Button styleButton) &&
                TryGetStyleOptions(lot, out List<StyleOption> options))
            {
                string currentStyle = TryGetCurrentStyleId(lot, out string styleId) ? styleId : null;
                StyleOption current = options.Find(option => option.id == currentStyle);
                keepStyles.TryGetValue(lot.data.lotIndex, out string savedChoice);
                StyleChoice choice = DecodeChoice(savedChoice);
                SetButtonText(styleButton, choice != null && choice.entireGroup ? choice.group + " / All the Group" : current == null ? "Default" : current.label);
                censusStyleTooltips[census] = choice != null && choice.entireGroup ? choice.group :
                    current == null ? "Default" : FormatStyleTooltip(current.label, current.group);
                styleButton.interactable = lot.data.state == LotState.Built;
            }

            if (keepToggles.TryGetValue(census, out Toggle toggle))
            {
                toggle.SetIsOnWithoutNotify(keepStyles.ContainsKey(lot.data.lotIndex));
                toggle.interactable = lot.data.state == LotState.Built;
            }
        }

        public void CaptureChangedCensusStyle(Census census)
        {
            LotUnit lot = GetCurrentLot(census);
            if (lot == null || !keepStyles.ContainsKey(lot.data.lotIndex)) return;
            if (TryGetCurrentStyleId(lot, out string styleId)) keepStyles[lot.data.lotIndex] = ChoiceForStyle(lot, styleId);
        }

        public void RefreshAppliedRevision(LotUnit lot)
        {
            if (lot != null && IsRegisteredLot(lot) && IsConstructionMenuActive(LotTool._.lotDesigner))
                appliedConstructionRevisions[lot] = constructionRevision;
        }

        public bool IsConstructionStyleOutdated(LotDesigner designer, LotUnit lot)
        {
            if (!IsConstructionMenuActive(designer) || lot == null || !IsRegisteredLot(lot)) return false;
            if (!LotTool._.urbanPlannerLots.Contains(lot)) return false;
            if (lot.rci != designer.selectedRCI) return false;
            if (lot.rci == RCI.S && lot.serviceType != designer.selectedService) return false;
            if (!lotContexts.TryGetValue(lot.data.lotIndex, out string context) ||
                !string.Equals(context, ConstructionContext(designer), StringComparison.Ordinal)) return false;
            if (lot.rci == RCI.I && lot.data.booleans != null && lot.data.booleans.Length > 7 && LotDesigner.booleans != null && LotDesigner.booleans.Length > 7)
            {
                if (lot.data.booleans[4] != LotDesigner.booleans[4] || lot.data.booleans[5] != LotDesigner.booleans[5]) return false;
                for (int i = 7; i < lot.data.booleans.Length && i < LotDesigner.booleans.Length && i <= 11; i++)
                    if (lot.data.booleans[i] != LotDesigner.booleans[i]) return false;
            }
            return !appliedConstructionRevisions.TryGetValue(lot, out int revision) || revision != constructionRevision;
        }

        public void ApplyStyleAfterOriginalPick(LotUnit lot)
        {
            if (lot == null || lot.data == null) return;

            string wanted = null;
            bool registered = IsRegisteredLot(lot);
            if (registered && lot.data.state == LotState.Provisional && LotTool._ != null && !LotTool._.IsApproving &&
                IsConstructionStyleOutdated(LotTool._.lotDesigner, lot))
            {
                string updated = GetConstructionStyle(LotTool._.lotDesigner.selectedRCI);
                if (string.IsNullOrEmpty(updated)) pendingStyles.Remove(lot.data.lotIndex);
                else pendingStyles[lot.data.lotIndex] = updated;
                appliedConstructionRevisions[lot] = constructionRevision;
            }
            if (registered && keepStyles.TryGetValue(lot.data.lotIndex, out string fixedStyle)) wanted = fixedStyle;
            else if (registered && pendingStyles.TryGetValue(lot.data.lotIndex, out string pendingStyle)) wanted = pendingStyle;
            else if (!registered && LotTool._ != null && IsConstructionMenuActive(LotTool._.lotDesigner))
                wanted = GetConstructionStyle(LotTool._.lotDesigner.selectedRCI);
            else if (registered && lot.data.state == LotState.Provisional && LotTool._ != null && IsConstructionMenuActive(LotTool._.lotDesigner) &&
                lotContexts.TryGetValue(lot.data.lotIndex, out string context) &&
                string.Equals(context, ConstructionContext(LotTool._.lotDesigner), StringComparison.Ordinal))
            {
                wanted = GetConstructionStyle(LotTool._.lotDesigner.selectedRCI);
                if (string.IsNullOrEmpty(wanted)) pendingStyles.Remove(lot.data.lotIndex);
                else pendingStyles[lot.data.lotIndex] = wanted;
                appliedConstructionRevisions[lot] = constructionRevision;
            }

            if (!string.IsNullOrEmpty(wanted) && !ApplyChoice(lot, wanted) && registered)
                LogWarning("Style selection unavailable for lot " + lot.data.lotIndex + ", estate " + lot.estate + "; game selection retained.");
        }

        private static bool IsRegisteredLot(LotUnit lot)
        {
            return LotManager.lots != null && lot.data.lotIndex >= 0 && lot.data.lotIndex < LotManager.lots.Length && LotManager.lots[lot.data.lotIndex] == lot;
        }

        private static LotUnit GetCurrentLot(Census census)
        {
            return AccessTools.Field(typeof(Census), "lu")?.GetValue(census) as LotUnit;
        }

        private static bool TryGetCurrentStyleId(LotUnit lot, out string styleId)
        {
            styleId = lot.data.buildingSetID;
            try
            {
                BuildingSets family = Assets._.GetBuildingSets(lot);
                if (!string.IsNullOrEmpty(styleId))
                {
                    for (int i = 0; i < family.lod0Sets.Length; i++)
                        if (SGModBuilding.GetID(family, i) == styleId) return true;
                }
                int index = lot.data.set != null && lot.data.set.Length > 0 ? lot.data.set[0] : 0;
                if (index >= 0 && index < family.lod0Sets.Length)
                {
                    styleId = SGModBuilding.GetID(family, index);
                    return true;
                }
            }
            catch (Exception exception)
            {
                Instance?.LogWarning("Could not resolve current style: " + exception.Message);
            }
            styleId = null;
            return false;
        }

        private static bool TryGetStyleOptions(LotUnit lot, List<string> ids, List<string> labels, List<string> groups)
        {
            ids.Clear();
            labels.Clear();
            groups.Clear();
            try
            {
                BuildingSets family = Assets._.GetBuildingSets(lot);
                for (int i = 0; i < family.lod0Sets.Length; i++)
                {
                    StyleOption display = GetStyleDisplay(family.lod0Sets[i], i);
                    ids.Add(SGModBuilding.GetID(family, i));
                    labels.Add(display.label);
                    groups.Add(display.group);
                }
                return true;
            }
            catch (Exception exception)
            {
                Instance?.LogWarning("Could not build style list: " + exception.Message);
                return false;
            }
        }

        private static bool TryGetStyleOptions(LotUnit lot, out List<StyleOption> options)
        {
            options = new List<StyleOption>();
            List<string> ids = new List<string>();
            List<string> labels = new List<string>();
            List<string> groups = new List<string>();
            if (!TryGetStyleOptions(lot, ids, labels, groups)) return false;
            BuildingSets family = Assets._.GetBuildingSets(lot);
            for (int i = 0; i < ids.Count; i++)
                options.Add(new StyleOption { id = ids[i], label = labels[i], group = groups[i], index = i, family = family });
            return true;
        }

        private static string ChoiceForStyle(LotUnit lot, string styleId)
        {
            if (TryGetStyleOptions(lot, out List<StyleOption> options))
            {
                StyleOption option = options.Find(item => item.id == styleId);
                if (option != null) return EncodeChoice(styleId, option.group, false);
            }
            return styleId;
        }

        private static string FormatStyleTooltip(string name, string group)
        {
            return string.IsNullOrEmpty(group) ? name : name + "\nGroup: " + group;
        }

        private static StyleOption GetStyleDisplay(Set style, int index)
        {
            string name = string.IsNullOrEmpty(style.contentID) ? "Style " + (index + 1) : style.name;
            string group = StyleGroup(style, name);
            if (name.IndexOf('/') < 0 && string.Equals(name, group, StringComparison.OrdinalIgnoreCase))
            {
                int contentSeparator = style.contentID == null ? -1 : style.contentID.LastIndexOf('/');
                if (contentSeparator >= 0 && contentSeparator < style.contentID.Length - 1)
                    name = style.contentID.Substring(contentSeparator + 1).Trim();
            }
            return new StyleOption { label = StyleItemLabel(name), group = group, index = index };
        }

        private static StyleOption FindStyleDisplay(string styleId)
        {
            if (string.IsNullOrEmpty(styleId) || Assets._ == null || Assets._.allBuildingSets == null) return null;
            if (styleDisplayCache.TryGetValue(styleId, out StyleOption cached)) return cached;
            foreach (BuildingSets family in Assets._.allBuildingSets)
            {
                if (family == null || family.lod0Sets == null) continue;
                for (int i = 0; i < family.lod0Sets.Length; i++)
                {
                    if (family.lod0Sets[i] == null || SGModBuilding.GetID(family, i) != styleId) continue;
                    StyleOption display = GetStyleDisplay(family.lod0Sets[i], i);
                    styleDisplayCache[styleId] = display;
                    return display;
                }
            }
            return null;
        }

        private static string FindGroupForStyle(string styleId)
        {
            return FindStyleDisplay(styleId)?.group;
        }

        private static int PickRandomGroupIndex(List<string> groups, string group)
        {
            List<int> matching = new List<int>();
            for (int i = 0; i < groups.Count; i++)
                if (string.Equals(groups[i], group, StringComparison.Ordinal)) matching.Add(i);
            return matching.Count == 0 ? -1 : matching[UnityEngine.Random.Range(0, matching.Count)];
        }

        private static bool ChoiceMatchesStyle(string value, LotUnit lot, string styleId)
        {
            StyleChoice choice = DecodeChoice(value);
            if (choice == null) return false;
            if (!choice.entireGroup && choice.id == styleId) return true;
            string group = choice.group ?? FindGroupForStyle(choice.id);
            if (string.IsNullOrEmpty(group) || !TryGetStyleOptions(lot, out List<StyleOption> options)) return false;
            return options.Exists(option => option.id == styleId && option.group == group);
        }

        private static bool ApplyChoice(LotUnit lot, string value)
        {
            StyleChoice choice = DecodeChoice(value);
            if (choice == null) return false;
            if (!choice.entireGroup && !string.IsNullOrEmpty(choice.id) && TryApplyStyle(lot, choice.id)) return true;

            string group = choice.group ?? FindGroupForStyle(choice.id);
            if (string.IsNullOrEmpty(group)) return false;
            List<string> ids = new List<string>();
            List<string> labels = new List<string>();
            List<string> groups = new List<string>();
            if (!TryGetStyleOptions(lot, ids, labels, groups)) return false;
            int index = PickRandomGroupIndex(groups, group);
            return index >= 0 && TryApplyStyle(lot, ids[index]);
        }

        private static string StyleItemLabel(string label)
        {
            int slash = label.IndexOf('/');
            return NormalStyleName(slash > 0 ? label.Substring(slash + 1).Trim() : label);
        }

        private static string StyleGroup(Set style, string label)
        {
            int slash = label.IndexOf('/');
            if (slash > 0) return NormalStyleName(label.Substring(0, slash).Trim());
            if (!string.IsNullOrEmpty(style.contentID))
            {
                int idSlash = style.contentID.IndexOf('/');
                string modId = idSlash > 0 ? style.contentID.Substring(0, idSlash) : style.contentID;
                SGMod mod = SGModManager.Mods.Find(candidate => candidate.manifest != null && candidate.manifest.id == modId);
                return NormalStyleName(mod == null ? modId : mod.Title);
            }
            return BuiltInGroupName;
        }

        private static string NormalStyleName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value;
            bool hasLetter = false;
            bool allUpper = true;
            foreach (char character in value)
            {
                if (!char.IsLetter(character)) continue;
                hasLetter = true;
                if (!char.IsUpper(character)) allUpper = false;
            }
            if (!hasLetter || !allUpper) return value;
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.ToLowerInvariant());
        }

        private static bool TryApplyStyle(LotUnit lot, string styleId)
        {
            try
            {
                BuildingSets family = Assets._.GetBuildingSets(lot);
                for (int i = 0; i < family.lod0Sets.Length; i++)
                {
                    if (SGModBuilding.GetID(family, i) != styleId) continue;
                    if (lot.data.set == null || lot.data.set.Length == 0) return false;
                    lot.data.set[0] = (byte)i;
                    lot.data.buildingSetID = styleId;
                    return true;
                }
            }
            catch (Exception exception)
            {
                Instance?.LogWarning("Could not apply style " + styleId + ": " + exception.Message);
            }
            return false;
        }

        private static void PlaceBelow(RectTransform control, RectTransform target, float gap)
        {
            if (control == null || target == null) return;
            RectTransform parent = control.parent as RectTransform;
            if (parent == null) return;
            Vector3[] corners = new Vector3[4];
            target.GetWorldCorners(corners);
            Vector2 position = ParentTopLeftPosition(parent, corners[0]);
            float width = target.rect.width;
            float height = control.rect.height;
            SGModUIResources.Place(control, position.x, position.y + gap, width, height);
        }

        private static void PlaceAbove(RectTransform control, RectTransform target, float gap)
        {
            if (control == null || target == null) return;
            RectTransform parent = control.parent as RectTransform;
            if (parent == null) return;
            Vector3[] corners = new Vector3[4];
            target.GetWorldCorners(corners);
            Vector2 position = ParentTopLeftPosition(parent, corners[1]);
            float width = target.rect.width;
            float height = target.rect.height;
            SGModUIResources.Place(control, position.x, position.y - height - gap, width, height);
        }

        private static Vector2 TopLeftPosition(RectTransform rect)
        {
            if (rect == null || rect.parent == null) return Vector2.zero;
            Vector3[] corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            return ParentTopLeftPosition(rect.parent as RectTransform, corners[1]);
        }

        private static void PlaceAt(RectTransform control, Vector2 position, float width, float height, float yOffset = 0)
        {
            if (control == null) return;
            SGModUIResources.Place(control, position.x, position.y + yOffset, width, height);
        }

        private static Vector2 ParentTopLeftPosition(RectTransform parent, Vector3 worldPoint)
        {
            if (parent == null) return Vector2.zero;
            Vector3 local = parent.InverseTransformPoint(worldPoint);
            return new Vector2(
                local.x + parent.rect.width * parent.pivot.x,
                parent.rect.height * (1f - parent.pivot.y) - local.y);
        }

        public static void MarkConstructionSelectionChanged()
        {
            if (Instance != null) Instance.constructionRevision++;
        }

        [HarmonyPatch(typeof(LotBuilding), nameof(LotBuilding.ConstructBlockData))]
        private static class ConstructBlockDataPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var pickStyles = AccessTools.Method(typeof(LotBuilding), nameof(LotBuilding.PickStyles));
                var applyStyle = AccessTools.Method(typeof(ConstructBlockDataPatch), nameof(ApplySelectedStyle));
                int matches = 0;
                foreach (CodeInstruction instruction in instructions)
                {
                    yield return instruction;
                    if (!instruction.Calls(pickStyles)) continue;
                    matches++;
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Call, applyStyle);
                }
                if (matches != 1)
                    throw new InvalidOperationException("Expected one PickStyles call in ConstructBlockData; found " + matches);
            }

            private static void ApplySelectedStyle(LotUnit lu)
            {
                try { Instance?.ApplyStyleAfterOriginalPick(lu); }
                catch (Exception exception) { Instance?.LogError("ConstructBlockData style selection failed: " + exception); }
            }
        }

        [HarmonyPatch(typeof(LotManager), nameof(LotManager.AddLot))]
        private static class AddLotPatch
        {
            private static void Postfix(LotUnit lu)
            {
                if (Instance == null || lu == null || lu.data.state != LotState.Provisional || LotTool._ == null) return;
                Instance.redesigningLots.Remove(lu.data.lotIndex);
                if (!Instance.IsConstructionMenuActive(LotTool._.lotDesigner)) return;
                string context = ConstructionContext(LotTool._.lotDesigner);
                if (!string.IsNullOrEmpty(context)) Instance.lotContexts[lu.data.lotIndex] = context;
                string styleId = Instance.GetConstructionStyle(LotTool._.lotDesigner.selectedRCI);
                if (string.IsNullOrEmpty(styleId)) Instance.pendingStyles.Remove(lu.data.lotIndex);
                else Instance.pendingStyles[lu.data.lotIndex] = styleId;
                Instance.appliedConstructionRevisions[lu] = Instance.constructionRevision;
            }
        }

        [HarmonyPatch(typeof(LotManager), nameof(LotManager.DestroyLot))]
        private static class DestroyLotPatch
        {
            private static void Prefix(LotUnit lu, bool keepForRedesign = false)
            {
                Instance?.RemoveLotRules(lu, keepForRedesign);
            }
        }

        [HarmonyPatch(typeof(LotManager), nameof(LotManager.RemoveProvisionalLot))]
        private static class RemoveProvisionalLotPatch
        {
            private static void Prefix(LotUnit lu)
            {
                Instance?.RemoveProvisionalRule(lu);
            }
        }

        [HarmonyPatch(typeof(Census), "SetupArchitectControls")]
        private static class SetupArchitectControlsPatch
        {
            private static void Postfix(Census __instance)
            {
                Instance?.RefreshCensusUI(__instance);
            }
        }

        [HarmonyPatch(typeof(Census), "UpdateData")]
        private static class CensusUpdatePatch
        {
            private static void Postfix(Census __instance)
            {
                Instance?.RefreshCensusUI(__instance);
            }
        }

        [HarmonyPatch(typeof(Census), nameof(Census.ChangeStyle))]
        private static class CensusStylePatch
        {
            private static void Postfix(Census __instance, int setToChange)
            {
                if (setToChange == 0) Instance?.CaptureChangedCensusStyle(__instance);
            }
        }

        [HarmonyPatch(typeof(LotDesigner), "Start")]
        private static class LotDesignerStartPatch
        {
            private static void Postfix(LotDesigner __instance)
            {
                Instance?.EnsureConstructionUI(__instance);
            }
        }

        [HarmonyPatch(typeof(LotDesigner), "Update")]
        private static class LotDesignerUpdatePatch
        {
            private static void Postfix(LotDesigner __instance)
            {
                if (Instance == null) return;
                Instance.EnsureConstructionUI(__instance);
                if (LotTool._ != null && Instance.IsConstructionMenuActive(__instance))
                    Instance.RefreshConstructionUI(__instance, LotTool._.lotHovered);
            }
        }

        [HarmonyPatch(typeof(LotDesigner), nameof(LotDesigner.UpdateStats))]
        private static class LotDesignerStatsPatch
        {
            private static void Postfix(LotDesigner __instance, LotUnit lu)
            {
                if (Instance == null) return;
                Instance.EnsureConstructionUI(__instance);
                Instance.RefreshConstructionUI(__instance, lu);
            }
        }

        [HarmonyPatch(typeof(LotDesigner), "Outdated")]
        private static class LotDesignerOutdatedPatch
        {
            private static void Postfix(LotDesigner __instance, LotUnit lu, ref bool __result)
            {
                if (Instance != null && Instance.IsConstructionStyleOutdated(__instance, lu)) __result = true;
            }
        }
    }
}
