using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KeepStyle
{
    public sealed class KeepStyleMod : SGCodeMod
    {
        [Serializable]
        public sealed class Settings
        {
            public bool allowShorterSteppedBuildings;
            public bool fixEntrances = true;
            public bool fixSetADoors = true;
        }


        [Serializable]
        private class SaveData
        {
            public List<StyleRule> keepStyles = new List<StyleRule>();
            public List<StyleRule> pendingStyles = new List<StyleRule>();
            public List<PaletteRule> lotPalettes = new List<PaletteRule>();
            public List<LotColorRule> lotColors = new List<LotColorRule>();
            public List<LotContext> lotContexts = new List<LotContext>();
        }



        [Serializable]
        private sealed class StyleRule
        {
            public int lotIndex;
            public string styleId;
        }


        [Serializable]
        private sealed class LotContext
        {
            public int lotIndex;
            public string context;
        }

        [Serializable]
        private sealed class PaletteRule
        {
            public int lotIndex;
            public int paletteIndex;
        }


        [Serializable]
        private sealed class LotColorRule
        {
            public int lotIndex;
            public int primary = -1;
            public int secondary = -1;
        }


        [Serializable]
        private sealed class ConstructionTabState
        {
            public string tabId;
            public string context;
            public int zoneType;
            public string styleChoice;
            public int paletteIndex = -1;
            public int primaryColor = -1;
            public int secondaryColor = -1;
        }

        private sealed class ColorChoice
        {
            public int primary = -1;
            public int secondary = -1;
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
            public bool hasWindowPosition;
            public float windowPositionX;
            public float windowPositionY;
            public bool multiSelectEnabled;
            public bool groupTooltipsEnabled = true;
            public List<ConstructionTabState> constructionTabs = new List<ConstructionTabState>();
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
            public string lastSavedContext;
            public string displayedChoice;
            public StyleChoice decodedChoice;
            public string tooltip;
            public string tooltipChoice;
            public BuildingSets tooltipFamily;
            public List<StyleOption> tooltipStyles;
            public List<StyleOption> allOptions;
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
            public bool isDefault;
            public int index = -1;
            public BuildingSets family;
            public EstateType estate;
            public BuildingHeight height;
            public bool hasEstate;
            public List<EstateType> previewEstates;
            public readonly List<StyleOption> variants = new List<StyleOption>();
            public readonly List<StyleOption> heightVariants = new List<StyleOption>();
        }

        [Serializable]
        private sealed class StyleSelection
        {
            public string group;
            public string label;
            public bool entireGroup;
        }

        [Serializable]
        private sealed class StyleChoice
        {
            public string id;
            public string group;
            public bool entireGroup;
            public List<StyleSelection> selections = new List<StyleSelection>();
        }

        private const string ChoicePrefix = "keepstyle:choice:";
        private const string BuiltInGroupName = "Built-In";

        private static string NormalizeStyleGroup(string group)
        {
            if (string.IsNullOrWhiteSpace(group)) return group;
            string normalized = group.Trim();
            int slash = normalized.IndexOf('/');
            if (slash >= 0) normalized = normalized.Substring(0, slash).TrimEnd();
            while (true)
            {
                int suffixStart = normalized.IndexOf('(');
                if (suffixStart < 0) break;
                int suffixEnd = normalized.IndexOf(')', suffixStart + 1);
                if (suffixEnd < 0) break;
                normalized = (normalized.Substring(0, suffixStart) + normalized.Substring(suffixEnd + 1)).Trim();
            }
            return normalized;
        }

        private static string EncodeChoice(string id, string group, bool entireGroup)
        {
            StyleChoice choice = new StyleChoice { id = id, group = NormalizeStyleGroup(group), entireGroup = entireGroup };
            if (entireGroup)
                choice.selections.Add(new StyleSelection { group = choice.group, entireGroup = true });
            else
            {
                StyleOption display = FindStyleDisplay(id);
                choice.selections.Add(new StyleSelection { group = choice.group ?? display?.group, label = display?.label ?? StyleItemLabel(id) });
            }
            return ChoicePrefix + JsonConvert.SerializeObject(choice);
        }

        private static StyleChoice DecodeChoice(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (!value.StartsWith(ChoicePrefix, StringComparison.Ordinal)) return new StyleChoice { id = value };
            try
            {
                StyleChoice choice = JsonConvert.DeserializeObject<StyleChoice>(value.Substring(ChoicePrefix.Length));
                if (choice == null) return null;
                choice.group = NormalizeStyleGroup(choice.group);
                if (choice.selections == null) choice.selections = new List<StyleSelection>();
                if (choice.selections.Count == 0 && choice.entireGroup && !string.IsNullOrEmpty(choice.group))
                    choice.selections.Add(new StyleSelection { group = choice.group, entireGroup = true });
                else if (choice.selections.Count == 0 && !string.IsNullOrEmpty(choice.id))
                {
                    StyleOption display = FindStyleDisplay(choice.id);
                    choice.selections.Add(new StyleSelection
                    {
                        group = NormalizeStyleGroup(choice.group ?? display?.group),
                        label = display?.label ?? StyleItemLabel(choice.id)
                    });
                }
                foreach (StyleSelection selection in choice.selections)
                    if (selection != null) selection.group = NormalizeStyleGroup(selection.group);
                return choice;
            }
            catch (Exception) { return null; }
        }

        private sealed class StylePicker
        {
            public GameObject window;
            public RectTransform rows;
            public ScrollRect scroll;
            public List<StyleOption> options;
            public Action<StyleOption> select;
            public StyleChoice selectedChoice;
            public StyleChoice draftChoice;
            public bool multiSelect;
            public Button multiSelectButton;
            public bool groupTooltipsEnabled;
            public Button groupTooltipsButton;
            public Button defaultButton;
            public Button selectAllButton;
            public Button selectNoneButton;
            public Button okButton;
            public Button cancelButton;
            public Action<StyleChoice> commitChoice;
            public float availableWidth;
            public int paletteIndex;
            public TMP_Dropdown paletteDropdown;
            public Transform paletteCaption;
            public Action<int> paletteChanged;
            public int primaryColor = -1;
            public int secondaryColor = -1;
            public Action<int, int, bool> colorsChanged;
            public Action randomGroup;
            public bool showRandom;
            public EstateType? incomeFilter;
            public EstateType selectionEstate;
            public BuildingHeight selectionHeight;
            public BuildingHeight? heightFilter;
            public List<EstateType> previewEstates;
            public Button randomButton;
            public string baseTitle;
            public TMP_Text titleText;
            public readonly Dictionary<EstateType, Button> estateButtons = new Dictionary<EstateType, Button>();
            public readonly Dictionary<BuildingHeight, Button> heightButtons = new Dictionary<BuildingHeight, Button>();
            public readonly List<ToolTipTrigger> tooltipTriggers = new List<ToolTipTrigger>();
            public RectTransform primaryHandle;
            public RectTransform secondaryHandle;
            public RectTransform primaryTrack;
            public RectTransform secondaryTrack;
            public readonly Dictionary<string, bool> collapsed = new Dictionary<string, bool>();
        }

        private sealed class StylePreviewRequest
        {
            public string key;
            public string path;
            public BuildingSets family;
            public int index;
        }

        private sealed class StyleTooltipPreview
        {
            public RectTransform panel;
            public RectTransform content;
            public string key;
            public ToolTipTrigger owner;
            public bool nativeTextEnabled;
            public bool nativeBackgroundEnabled;
            public bool nativeStateCaptured;
        }

        private sealed class StyleTooltipCard
        {
            public StyleOption option;
            public List<List<StyleOption>> modelGroups;
            public float width;
            public float x;
            public float y;
        }

        private sealed class StyleTooltipLayout
        {
            public float panelWidth;
            public float panelHeight;
            public float titleHeight;
            public float topOffset;
            public float previewSize;
            public float tileHeight;
            public float contentHeight;
            public List<List<StyleTooltipCard>> rows;
            public List<float> rowWidths;
        }

        private sealed class TooltipPaletteState
        {
            public int paletteIndex;
            public int primaryColor = -1;
            public int secondaryColor = -1;
        }

        public static KeepStyleMod Instance;
        internal string DoorLogFolder => SettingsFolder;
        [ThreadStatic] private static LotUnit steppedSectionContextLot;
        [ThreadStatic] private static int? steppedSectionContextFloors;
        public Settings settings;

        private readonly Dictionary<int, string> keepStyles = new Dictionary<int, string>();
        private readonly Dictionary<int, string> pendingStyles = new Dictionary<int, string>();
        private readonly Dictionary<int, string> constructionStyles = new Dictionary<int, string>();
        private readonly Dictionary<string, string> contextualConstructionStyles = new Dictionary<string, string>();
        private readonly Dictionary<string, int> contextualConstructionZoneTypes = new Dictionary<string, int>();
        private readonly Dictionary<int, int> lotPalettes = new Dictionary<int, int>();
        private readonly Dictionary<int, int> constructionPalettes = new Dictionary<int, int>();
        private readonly Dictionary<string, int> contextualConstructionPalettes = new Dictionary<string, int>();
        private readonly Dictionary<int, ColorChoice> lotColorChoices = new Dictionary<int, ColorChoice>();
        private readonly Dictionary<int, ColorChoice> constructionColorChoices = new Dictionary<int, ColorChoice>();
        private readonly Dictionary<string, ColorChoice> contextualConstructionColorChoices = new Dictionary<string, ColorChoice>();
        private readonly Dictionary<string, ConstructionTabState> constructionTabStates = new Dictionary<string, ConstructionTabState>();
        private readonly Dictionary<int, string> lotContexts = new Dictionary<int, string>();
        private readonly Dictionary<string, bool> collapsedStyleGroups = new Dictionary<string, bool>();
        private readonly Dictionary<LotDesigner, ConstructionUi> constructionUIs = new Dictionary<LotDesigner, ConstructionUi>();
        private readonly Dictionary<Census, Toggle> keepToggles = new Dictionary<Census, Toggle>();
        private readonly HashSet<Census> placedKeepToggles = new HashSet<Census>();
        private readonly Dictionary<Census, Button> censusStyleButtons = new Dictionary<Census, Button>();
        private readonly Dictionary<Census, string> censusStyleTooltips = new Dictionary<Census, string>();
        private readonly Dictionary<Census, List<StyleOption>> censusTooltipStyles = new Dictionary<Census, List<StyleOption>>();
        private readonly Dictionary<ToolTipTrigger, Func<List<StyleOption>>> styleTooltipOptions = new Dictionary<ToolTipTrigger, Func<List<StyleOption>>>();
        private readonly Dictionary<ToolTipTrigger, Func<bool>> styleTooltipGroupSelection = new Dictionary<ToolTipTrigger, Func<bool>>();
        private readonly HashSet<ToolTipTrigger> styleTooltipAllVariants = new HashSet<ToolTipTrigger>();
        private readonly Dictionary<ToolTipTrigger, Func<TooltipPaletteState>> styleTooltipPalettes = new Dictionary<ToolTipTrigger, Func<TooltipPaletteState>>();
        private readonly Dictionary<ToolTip, StyleTooltipPreview> styleTooltipImages = new Dictionary<ToolTip, StyleTooltipPreview>();
        private static readonly MethodInfo TooltipReposition = AccessTools.Method(typeof(ToolTip), "SetFixedPosition");
        private static readonly FieldInfo CensusColorSliderA = AccessTools.Field(typeof(Census), "sliderColorA");
        private static readonly FieldInfo CensusColorSliderB = AccessTools.Field(typeof(Census), "sliderColorB");
        private readonly Dictionary<LotUnit, int> appliedConstructionRevisions = new Dictionary<LotUnit, int>();
        private readonly HashSet<int> redesigningLots = new HashSet<int>();
        private readonly HashSet<int> committingStyleChoices = new HashSet<int>();
        private readonly Dictionary<string, Sprite> stylePreviewCache = new Dictionary<string, Sprite>();
        private readonly Dictionary<string, List<Action<Sprite>>> stylePreviewCallbacks = new Dictionary<string, List<Action<Sprite>>>();
        private readonly Queue<StylePreviewRequest> stylePreviewQueue = new Queue<StylePreviewRequest>();
        private static Sprite roundedPreviewMask;
        private static Sprite selectedPreviewOutline;
        private static Sprite collapsedGroupArrow;
        private static Sprite expandedGroupArrow;
        private static Sprite solidTooltipSprite;
        private static readonly Dictionary<BuildingHeight, Sprite> heightFilterIcons = new Dictionary<BuildingHeight, Sprite>();
        private static readonly FieldInfo DropdownPopupField = AccessTools.Field(typeof(TMP_Dropdown), "m_Dropdown");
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
        private static readonly Dictionary<string, List<StyleOption>> styleVariantOptionsCache = new Dictionary<string, List<StyleOption>>(StringComparer.Ordinal);
        private static BuildingSets[] cachedStyleFamilies;
        private static HashSet<string> cachedExactFamilyKeys = new HashSet<string>(StringComparer.Ordinal);
        private Vector2 stylePickerPosition;
        private bool hasStylePickerPosition;
        private bool multiSelectEnabled;
        private bool groupTooltipsEnabled = true;
        private StyleGroupSettings persistentData = new StyleGroupSettings();
        private const string GlobalSettingsFileName = "KeepStyle.json";
        private const string CityDataFileName = "lot-state.json";
        private const string PreviewCacheVersion = "preview-v22";
        private static readonly FieldInfo PreviewScratchLotField = AccessTools.Field(typeof(SGModBuildingCategory), "scratchLot");
        private static readonly FieldInfo PreviewStageObjectField = AccessTools.Field(typeof(UIPreviewGenerator), "stageObject");

        public override void OnLoad()
        {
            Instance = this;
            LotDoorAccessPatch.BeginLogSession();
            LotDoorAccessPatch.WriteLog("session-start module=" + typeof(KeepStyleMod).Assembly.ManifestModule.ModuleVersionId +
                " diagnostics=" + LotDoorAccessPatch.LoggingEnabledForDiagnostics);
            CleanupOldPreviewCache();
            settings = SGModSettings.Load<Settings>(this) ?? new Settings();
            LoadPersistentData();
            SaveKeepStyleJson();
            Harmony.PatchAll(typeof(KeepStyleMod).Assembly);
            SGModAPI.LotBuilt += OnLotBuilt;
            SGModAPI.LotRemoved += OnLotRemoved;
        }

        private void CleanupOldPreviewCache()
        {
            string currentFolder = Path.Combine(SettingsFolder, "style-previews");
            string legacyFolder = Path.Combine(Application.persistentDataPath, "KeepStyle", "style-previews");
            string currentSuffix = Uri.EscapeDataString("|" + PreviewCacheVersion) + ".png";
            foreach (string folder in new[] { currentFolder, legacyFolder })
            {
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    bool current = string.Equals(Path.GetFullPath(folder), Path.GetFullPath(currentFolder), StringComparison.OrdinalIgnoreCase);
                    foreach (string path in Directory.EnumerateFiles(folder, "*.png", SearchOption.TopDirectoryOnly))
                    {
                        if (current && Path.GetFileName(path).EndsWith(currentSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                        try { File.Delete(path); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static List<StyleSelection> ChoiceSelections(StyleChoice choice)
        {
            if (choice == null) return new List<StyleSelection>();
            if (choice.selections != null && choice.selections.Count > 0) return choice.selections;
            if (choice.entireGroup && !string.IsNullOrEmpty(choice.group))
                return new List<StyleSelection> { new StyleSelection { group = NormalizeStyleGroup(choice.group), entireGroup = true } };
            if (!string.IsNullOrEmpty(choice.id))
            {
                StyleOption display = FindStyleDisplay(choice.id);
                return new List<StyleSelection> { new StyleSelection { group = NormalizeStyleGroup(choice.group ?? display?.group), label = display?.label ?? StyleItemLabel(choice.id) } };
            }
            return new List<StyleSelection>();
        }

        private static string EncodeChoice(StyleChoice choice)
        {
            List<StyleSelection> selections = ChoiceSelections(choice);
            if (selections.Count == 0) return null;
            choice.selections = selections;
            return ChoicePrefix + JsonConvert.SerializeObject(choice);
        }

        private static bool ChoiceHasGroup(StyleChoice choice, string group)
        {
            return ChoiceSelections(choice).Exists(selection => selection.entireGroup && string.Equals(selection.group, group, StringComparison.Ordinal));
        }

        private static bool ChoiceHasStyle(StyleChoice choice, string group, string label)
        {
            return ChoiceHasGroup(choice, group) || ChoiceSelections(choice).Exists(selection => !selection.entireGroup &&
                string.Equals(selection.group, group, StringComparison.Ordinal) && string.Equals(selection.label, label, StringComparison.Ordinal));
        }

        private static StyleChoice CloneChoice(StyleChoice choice)
        {
            StyleChoice clone = new StyleChoice();
            foreach (StyleSelection selection in ChoiceSelections(choice))
                clone.selections.Add(new StyleSelection { group = selection.group, label = selection.label, entireGroup = selection.entireGroup });
            return clone;
        }

        private static StyleChoice SetVisibleGroupChoice(StyleChoice source, string group,
            List<StyleOption> allGroupStyles, List<StyleOption> visibleStyles, bool selected)
        {
            StyleChoice result = CloneChoice(source);
            HashSet<string> visibleLabels = new HashSet<string>(
                (visibleStyles ?? new List<StyleOption>()).ConvertAll(option => option.label), StringComparer.Ordinal);
            bool entireGroupSelected = ChoiceHasGroup(result, group);
            if (entireGroupSelected)
            {
                if (selected) return result;
                result.selections.RemoveAll(selection => selection.entireGroup && selection.group == group);
                foreach (StyleOption option in allGroupStyles ?? new List<StyleOption>())
                    if (option != null && !visibleLabels.Contains(option.label) &&
                        !result.selections.Exists(selection => !selection.entireGroup && selection.group == group && selection.label == option.label))
                        result.selections.Add(new StyleSelection { group = group, label = option.label });
                return result;
            }

            result.selections.RemoveAll(selection => !selection.entireGroup && selection.group == group &&
                visibleLabels.Contains(selection.label));
            if (selected)
            {
                List<StyleOption> members = allGroupStyles ?? new List<StyleOption>();
                List<StyleOption> visible = visibleStyles ?? new List<StyleOption>();
                if (visible.Count == members.Count)
                {
                    result.selections.RemoveAll(selection => selection.group == group);
                    result.selections.Add(new StyleSelection { group = group, entireGroup = true });
                }
                else
                {
                    foreach (StyleOption option in visible)
                        if (option != null && !result.selections.Exists(selection => !selection.entireGroup &&
                            selection.group == group && selection.label == option.label))
                            result.selections.Add(new StyleSelection { group = group, label = option.label });
                }
            }
            return result;
        }

        private static StyleChoice ToggleStyleChoice(StyleChoice source, StyleOption option, List<StyleOption> options)
        {
            StyleChoice result = CloneChoice(source);
            bool wasSelected = ChoiceHasStyle(result, option.group, option.label);
            if (ChoiceHasGroup(result, option.group))
            {
                result.selections.RemoveAll(selection => selection.entireGroup && selection.group == option.group);
                foreach (StyleOption sibling in options)
                    if (!sibling.isDefault && sibling.group == option.group && sibling.label != option.label &&
                        !result.selections.Exists(selection => !selection.entireGroup && selection.group == sibling.group && selection.label == sibling.label))
                        result.selections.Add(new StyleSelection { group = sibling.group, label = sibling.label });
            }
            bool exists = result.selections.Exists(selection => !selection.entireGroup && selection.group == option.group && selection.label == option.label);
            if (wasSelected || exists)
                result.selections.RemoveAll(selection => !selection.entireGroup && selection.group == option.group && selection.label == option.label);
            else
                result.selections.Add(new StyleSelection { group = option.group, label = option.label });
            return result;
        }

        private static List<StyleOption> ResolveChoiceOptions(StyleChoice choice, List<StyleOption> options, LotUnit lot)
        {
            List<StyleOption> result = new List<StyleOption>();
            if (options == null) return result;
            foreach (StyleOption option in options)
            {
                if (option == null || option.isDefault || !ChoiceHasStyle(choice, option.group, option.label)) continue;
                StyleOption variant = lot == null ? option : GetStyleVariant(option, lot.estate, GetLotBuildingHeight(lot));
                if (variant != null) result.Add(variant);
            }
            return result;
        }

        private static string FormatChoice(StyleChoice choice, List<StyleOption> options, bool abbreviate)
        {
            List<StyleSelection> selections = ChoiceSelections(choice);
            if (selections.Count == 0) return "Default";
            bool shorten = abbreviate && selections.Count > 1;
            Func<string, string> display = value => shorten && value != null && value.Length > 3 ? value.Substring(0, 3) : value;
            List<string> groupOrder = new List<string>();
            if (options != null)
                foreach (StyleOption option in options)
                    if (option != null && !option.isDefault && ChoiceHasStyle(choice, option.group, option.label) && !groupOrder.Contains(option.group))
                        groupOrder.Add(option.group);
            foreach (StyleSelection selection in selections)
                if (!groupOrder.Contains(selection.group)) groupOrder.Add(selection.group);
            List<string> parts = new List<string>();
            foreach (string group in groupOrder)
            {
                if (ChoiceHasGroup(choice, group))
                {
                    parts.Add(display(NormalStyleName(group)));
                    continue;
                }
                List<string> labels = new List<string>();
                if (options != null)
                    foreach (StyleOption option in options)
                        if (option != null && !option.isDefault && option.group == group && ChoiceHasStyle(choice, group, option.label) && !labels.Contains(option.label))
                            labels.Add(option.label);
                foreach (StyleSelection selection in selections)
                    if (!selection.entireGroup && selection.group == group && !labels.Contains(selection.label)) labels.Add(selection.label);
                List<string> shown = labels.ConvertAll(label => display(StyleItemLabel(label)));
                if (shown.Count > 0) parts.Add(display(NormalStyleName(group)) + " [" + string.Join(", ", shown) + "]");
            }
            return parts.Count == 0 ? "Default" : string.Join(", ", parts);
        }

        private static List<StyleOption> ChoiceTooltipOptions(StyleChoice choice, List<StyleOption> options)
        {
            return ResolveChoiceOptions(choice, options, null);
        }

        public override void OnSettingsUI(SGModSettingsUI ui)
        {
            ui.AddHeader("Keep Style");
            ui.AddToggle("Allow shorter stepped buildings", settings.allowShorterSteppedBuildings, enabled =>
            {
                settings.allowShorterSteppedBuildings = enabled;
                SGModSettings.Save(this, settings);
            });
            ui.AddToggle("Fix Entrances", settings.fixEntrances, enabled =>
            {
                settings.fixEntrances = enabled;
                SGModSettings.Save(this, settings);
            });
            ui.AddToggle("Fix SetA Doors", settings.fixSetADoors, enabled =>
            {
                settings.fixSetADoors = enabled;
                SGModSettings.Save(this, settings);
            });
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
            contextualConstructionZoneTypes.Clear();
            lotPalettes.Clear();
            constructionPalettes.Clear();
            contextualConstructionPalettes.Clear();
            lotColorChoices.Clear();
            constructionColorChoices.Clear();
            contextualConstructionColorChoices.Clear();
            lotContexts.Clear();
            LoadConstructionPreferences(persistentData);
            constructionUIs.Clear();
            keepToggles.Clear();
            placedKeepToggles.Clear();
            censusStyleButtons.Clear();
            censusStyleTooltips.Clear();
            censusTooltipStyles.Clear();
            styleTooltipOptions.Clear();
            styleTooltipGroupSelection.Clear();
            styleTooltipAllVariants.Clear();
            styleTooltipPalettes.Clear();
            styleTooltipImages.Clear();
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
            string path = Path.Combine(folder, CityDataFileName);
            if (File.Exists(path))
            {
                SaveData data = JsonConvert.DeserializeObject<SaveData>(File.ReadAllText(path));
                if (data == null) throw new InvalidDataException("Keep Style city data is empty.");
                LoadCityData(data);
            }
        }

        public override void OnSave(string folder)
        {
            if (stylePicker?.window != null) CaptureStylePickerPosition(stylePicker.window.transform as RectTransform);
            SaveData data = new SaveData
            {
                keepStyles = ToRules(keepStyles),
                pendingStyles = ToRules(pendingStyles),
                lotPalettes = ToPaletteRules(lotPalettes),
                lotColors = ToLotColors(lotColorChoices)
            };
            foreach (KeyValuePair<int, string> pair in lotContexts)
                data.lotContexts.Add(new LotContext { lotIndex = pair.Key, context = pair.Value });
            File.WriteAllText(Path.Combine(folder, CityDataFileName), JsonConvert.SerializeObject(data, Formatting.Indented));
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



        private static void LoadPaletteRules(List<PaletteRule> rules, Dictionary<int, int> target)
        {
            if (rules == null) return;
            foreach (PaletteRule rule in rules)
                if (rule != null && rule.lotIndex >= 0 && rule.paletteIndex >= 0)
                    target[rule.lotIndex] = rule.paletteIndex;
        }

        private static List<PaletteRule> ToPaletteRules(Dictionary<int, int> source)
        {
            List<PaletteRule> result = new List<PaletteRule>(source.Count);
            foreach (KeyValuePair<int, int> pair in source)
                result.Add(new PaletteRule { lotIndex = pair.Key, paletteIndex = pair.Value });
            return result;
        }



        private static void LoadLotColors(List<LotColorRule> rules, Dictionary<int, ColorChoice> target)
        {
            if (rules == null) return;
            foreach (LotColorRule rule in rules)
                if (rule != null && rule.lotIndex >= 0)
                    target[rule.lotIndex] = new ColorChoice { primary = rule.primary, secondary = rule.secondary };
        }

        private static List<LotColorRule> ToLotColors(Dictionary<int, ColorChoice> source)
        {
            List<LotColorRule> result = new List<LotColorRule>(source.Count);
            foreach (KeyValuePair<int, ColorChoice> pair in source)
                result.Add(new LotColorRule { lotIndex = pair.Key, primary = pair.Value.primary, secondary = pair.Value.secondary });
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


        private static List<GroupState> ToGroupStates(Dictionary<string, bool> source)
        {
            List<GroupState> result = new List<GroupState>(source.Count);
            foreach (KeyValuePair<string, bool> pair in source)
                result.Add(new GroupState { group = pair.Key, collapsed = pair.Value });
            return result;
        }

        private void LoadPersistentData()
        {
            string path = Path.Combine(SettingsFolder, GlobalSettingsFileName);
            if (File.Exists(path))
            {
                try { persistentData = JsonConvert.DeserializeObject<StyleGroupSettings>(File.ReadAllText(path)) ?? new StyleGroupSettings(); }
                catch (Exception) { persistentData = new StyleGroupSettings(); }
            }

            if (persistentData.groups == null) persistentData.groups = new List<GroupState>();
            LoadGroupStates(persistentData.groups, collapsedStyleGroups);
            hasStylePickerPosition = persistentData.hasWindowPosition;
            stylePickerPosition = new Vector2(persistentData.windowPositionX, persistentData.windowPositionY);
            multiSelectEnabled = persistentData.multiSelectEnabled;
            groupTooltipsEnabled = persistentData.groupTooltipsEnabled;
            LoadConstructionPreferences(persistentData);
        }

        private void SetMultiSelectEnabled(bool enabled)
        {
            multiSelectEnabled = enabled;
            if (persistentData == null) persistentData = new StyleGroupSettings();
            persistentData.multiSelectEnabled = enabled;
            SaveKeepStyleJson();
        }

        private void SaveKeepStyleJson()
        {
            try
            {
                if (persistentData == null) persistentData = new StyleGroupSettings();
                persistentData.groups = ToGroupStates(collapsedStyleGroups);
                persistentData.hasWindowPosition = hasStylePickerPosition;
                persistentData.windowPositionX = stylePickerPosition.x;
                persistentData.windowPositionY = stylePickerPosition.y;
                persistentData.multiSelectEnabled = multiSelectEnabled;
                persistentData.groupTooltipsEnabled = groupTooltipsEnabled;
                persistentData.constructionTabs = new List<ConstructionTabState>(constructionTabStates.Values);
                Directory.CreateDirectory(SettingsFolder);
                File.WriteAllText(Path.Combine(SettingsFolder, GlobalSettingsFileName), JsonConvert.SerializeObject(persistentData, Formatting.Indented));
            }
            catch (Exception) { }
        }

        private void LoadCityData(SaveData state)
        {
            keepStyles.Clear(); pendingStyles.Clear(); lotPalettes.Clear(); lotColorChoices.Clear(); lotContexts.Clear();
            committingStyleChoices.Clear();
            LoadRules(state.keepStyles, keepStyles);
            LoadRules(state.pendingStyles, pendingStyles);
            LoadPaletteRules(state.lotPalettes, lotPalettes);
            LoadLotColors(state.lotColors, lotColorChoices);
            if (state.lotContexts != null)
                foreach (LotContext rule in state.lotContexts)
                    if (rule != null && rule.lotIndex >= 0 && !string.IsNullOrEmpty(rule.context)) lotContexts[rule.lotIndex] = rule.context;
        }

        private void LoadConstructionPreferences(StyleGroupSettings settings)
        {
            if (settings == null) return;
            constructionStyles.Clear();
            contextualConstructionStyles.Clear();
            contextualConstructionZoneTypes.Clear();
            constructionPalettes.Clear();
            contextualConstructionPalettes.Clear();
            constructionColorChoices.Clear();
            contextualConstructionColorChoices.Clear();
            constructionTabStates.Clear();

            if (settings.constructionTabs != null && settings.constructionTabs.Count > 0)
            {
                foreach (ConstructionTabState tab in settings.constructionTabs)
                {
                    if (tab == null) continue;
                    string tabId = string.IsNullOrEmpty(tab.tabId)
                        ? GetConstructionTabId(tab.zoneType, tab.context)
                        : tab.tabId;
                    constructionTabStates[tabId] = new ConstructionTabState
                    {
                        tabId = tabId,
                        context = tab.context,
                        zoneType = tab.zoneType,
                        styleChoice = tab.styleChoice ?? string.Empty,
                        paletteIndex = tab.paletteIndex,
                        primaryColor = tab.primaryColor,
                        secondaryColor = tab.secondaryColor
                    };
                    if (string.IsNullOrEmpty(tab.context))
                    {
                        if (!string.IsNullOrEmpty(tab.styleChoice)) constructionStyles[tab.zoneType] = tab.styleChoice;
                        if (tab.paletteIndex >= 0) constructionPalettes[tab.zoneType] = tab.paletteIndex;
                        if (tab.primaryColor >= -1 && tab.secondaryColor >= -1)
                            constructionColorChoices[tab.zoneType] = new ColorChoice { primary = tab.primaryColor, secondary = tab.secondaryColor };
                    }
                    else
                    {
                        contextualConstructionZoneTypes[tab.context] = tab.zoneType;
                        contextualConstructionStyles[tab.context] = tab.styleChoice ?? string.Empty;
                        if (tab.paletteIndex >= 0) contextualConstructionPalettes[tab.context] = tab.paletteIndex;
                        if (tab.primaryColor >= -1 && tab.secondaryColor >= -1)
                            contextualConstructionColorChoices[tab.context] = new ColorChoice { primary = tab.primaryColor, secondary = tab.secondaryColor };
                    }
                }
                return;
            }

        }


        private static string GetConstructionTabId(int zoneType, string context)
        {
            return zoneType.ToString(CultureInfo.InvariantCulture) + "|" + (context ?? "zone-default");
        }

        private void StoreConstructionTabState(int zoneType, string context, string styleChoice, int paletteIndex, ColorChoice colors)
        {
            string id = GetConstructionTabId(zoneType, context);
            constructionTabStates[id] = new ConstructionTabState
            {
                tabId = id,
                context = context,
                zoneType = zoneType,
                styleChoice = styleChoice ?? string.Empty,
                paletteIndex = paletteIndex,
                primaryColor = colors == null ? -1 : colors.primary,
                secondaryColor = colors == null ? -1 : colors.secondary
            };
        }





        private void RememberConstructionTab(LotDesigner designer, int paletteIndex, ColorChoice colors)
        {
            if (designer == null) return;
            int zoneType = ZoneType(designer.selectedRCI);
            string context = ConstructionContext(designer);
            string styleChoice = GetConstructionStyle(designer.selectedRCI) ?? string.Empty;
            if (string.IsNullOrEmpty(context))
            {
                if (styleChoice.Length > 0) constructionStyles[zoneType] = styleChoice;
                else constructionStyles.Remove(zoneType);
                if (paletteIndex >= 0) constructionPalettes[zoneType] = paletteIndex;
                constructionColorChoices[zoneType] = CopyColorChoice(colors);
            }
            else
            {
                contextualConstructionZoneTypes[context] = zoneType;
                contextualConstructionStyles[context] = styleChoice;
                if (paletteIndex >= 0) contextualConstructionPalettes[context] = paletteIndex;
                contextualConstructionColorChoices[context] = CopyColorChoice(colors);
            }
            StoreConstructionTabState(zoneType, context, styleChoice, paletteIndex, colors);
            SaveKeepStyleJson();
        }

        private void OnLotBuilt(LotUnit lot)
        {
            if (lot == null) return;
            int lotIndex = lot.data.lotIndex;
            if (!lotPalettes.ContainsKey(lotIndex))
            {
                if (lotContexts.TryGetValue(lotIndex, out string lotContext) && contextualConstructionPalettes.TryGetValue(lotContext, out int contextualPalette))
                    lotPalettes[lotIndex] = contextualPalette;
                else if (constructionPalettes.TryGetValue(ZoneType(lot.rci), out int zonePalette))
                    lotPalettes[lotIndex] = zonePalette;
            }
            if (lotContexts.TryGetValue(lotIndex, out string context) && contextualConstructionColorChoices.TryGetValue(context, out ColorChoice contextualColors))
                lotColorChoices[lotIndex] = CopyColorChoice(contextualColors);
            else if (constructionColorChoices.TryGetValue(ZoneType(lot.rci), out ColorChoice zoneColors))
                lotColorChoices[lotIndex] = CopyColorChoice(zoneColors);
            if (!pendingStyles.TryGetValue(lotIndex, out string pendingStyle))
            {
                SaveKeepStyleJson();
                return;
            }

            pendingStyles.Remove(lotIndex);
            if (TryGetCurrentStyleId(lot, out string actualStyle) && ChoiceMatchesStyle(pendingStyle, lot, actualStyle))
                keepStyles[lotIndex] = pendingStyle;
            else
                keepStyles.Remove(lotIndex);
            SaveKeepStyleJson();
        }

        private void OnLotRemoved(LotUnit lot)
        {
            if (lot == null) return;
            int lotIndex = lot.data.lotIndex;
            if (redesigningLots.Remove(lotIndex)) return;
            keepStyles.Remove(lotIndex);
            pendingStyles.Remove(lotIndex);
            lotContexts.Remove(lotIndex);
            lotPalettes.Remove(lotIndex);
            lotColorChoices.Remove(lotIndex);
            SaveKeepStyleJson();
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
            SaveKeepStyleJson();
        }

        public bool IsConstructionMenuActive(LotDesigner designer)
        {
            if (designer == null || !designer.isActiveAndEnabled) return false;
            if (LotTool._ == null || LotTool._.lotDesigner != designer) return false;
            return true;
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
            LotDesigner designer = LotTool._ == null ? null : LotTool._.lotDesigner;
            string context = designer != null && designer.selectedRCI == zone ? ConstructionContext(designer) : null;
            string currentStyleId = GetConstructionStyle(zone);
            bool choiceChanged = !string.Equals(currentStyleId, styleId, StringComparison.Ordinal);
            if (context != null)
            {
                string normalizedStyleId = styleId ?? string.Empty;
                if (contextualConstructionStyles.TryGetValue(context, out string stored) &&
                    string.Equals(stored, normalizedStyleId, StringComparison.Ordinal)) return;
                contextualConstructionZoneTypes[context] = zoneType;
                contextualConstructionStyles[context] = styleId ?? string.Empty;
            }
            else
            {
                bool hasStored = constructionStyles.TryGetValue(zoneType, out string stored);
                if (string.IsNullOrEmpty(styleId))
                {
                    if (!hasStored) return;
                    constructionStyles.Remove(zoneType);
                }
                else
                {
                    if (hasStored && string.Equals(stored, styleId, StringComparison.Ordinal)) return;
                    constructionStyles[zoneType] = styleId;
                }
            }
            if (choiceChanged) constructionRevision++;
            if (designer != null)
                StoreConstructionTabState(zoneType, context, styleId ?? string.Empty,
                    GetConstructionPalette(designer, designer.colorDropdown == null ? 0 : designer.colorDropdown.value),
                    GetConstructionColors(designer));
            SaveKeepStyleJson();
        }

        private int GetConstructionPalette(LotDesigner designer, int fallback)
        {
            if (designer == null) return fallback;
            string context = ConstructionContext(designer);
            if (!string.IsNullOrEmpty(context) && contextualConstructionPalettes.TryGetValue(context, out int contextual))
                return contextual;
            return constructionPalettes.TryGetValue(ZoneType(designer.selectedRCI), out int palette) ? palette : fallback;
        }

        private ColorChoice GetConstructionColors(LotDesigner designer)
        {
            if (designer == null) return new ColorChoice();
            string context = ConstructionContext(designer);
            if (!string.IsNullOrEmpty(context) && contextualConstructionColorChoices.TryGetValue(context, out ColorChoice contextual))
                return CopyColorChoice(contextual);
            return constructionColorChoices.TryGetValue(ZoneType(designer.selectedRCI), out ColorChoice choice)
                ? CopyColorChoice(choice) : new ColorChoice();
        }

        private void SetConstructionColors(LotDesigner designer, int primary, int secondary)
        {
            if (designer == null) return;
            string context = ConstructionContext(designer);
            ColorChoice choice = new ColorChoice { primary = primary, secondary = secondary };
            if (!string.IsNullOrEmpty(context))
            {
                contextualConstructionZoneTypes[context] = ZoneType(designer.selectedRCI);
                contextualConstructionColorChoices[context] = choice;
            }
            else constructionColorChoices[ZoneType(designer.selectedRCI)] = choice;
            StoreConstructionTabState(ZoneType(designer.selectedRCI), context,
                GetConstructionStyle(designer.selectedRCI) ?? string.Empty,
                GetConstructionPalette(designer, designer.colorDropdown == null ? 0 : designer.colorDropdown.value), choice);
            SaveKeepStyleJson();
        }

        private void SetLotColors(LotUnit lot, int primary, int secondary)
        {
            if (lot?.data == null || lot.data.lotIndex < 0) return;
            lotColorChoices[lot.data.lotIndex] = new ColorChoice { primary = primary, secondary = secondary };
        }

        private static ColorChoice CopyColorChoice(ColorChoice choice)
        {
            return choice == null ? new ColorChoice() : new ColorChoice { primary = choice.primary, secondary = choice.secondary };
        }

        private static ColorChoice GetColorsFromLot(LotUnit lot, int paletteIndex)
        {
            ColorChoice result = new ColorChoice();
            if (lot?.data?.colors == null || lot.data.colors.Length <= 2 || ColorManager._?.wallColorSets == null ||
                paletteIndex < 0 || paletteIndex >= ColorManager._.wallColorSets.Length) return result;
            ColorSet palette = ColorManager._.wallColorSets[paletteIndex];
            if (palette?.colorSet == null || palette.colorSet.Length == 0) return result;
            result.primary = ResolveColorIndex(lot.data.colors[0], paletteIndex, palette);
            result.secondary = ResolveColorIndex(lot.data.colors[2], paletteIndex, palette);
            return result;
        }

        private static int ResolveColorIndex((byte, byte) lotColor, int paletteIndex, ColorSet palette)
        {
            if (lotColor.Item1 == paletteIndex && lotColor.Item2 < palette.colorSet.Length) return lotColor.Item2;
            if (lotColor.Item1 < ColorManager._.wallColorSets.Length)
            {
                ColorSet source = ColorManager._.wallColorSets[lotColor.Item1];
                if (source?.colorSet != null && lotColor.Item2 < source.colorSet.Length)
                {
                    Color color = source.colorSet[lotColor.Item2];
                    for (int i = 0; i < palette.colorSet.Length; i++)
                        if (palette.colorSet[i] == color) return i;
                }
            }
            return -1;
        }

        private static void ApplyColorChoiceToLotData(LotUnit lot, int paletteIndex, ColorChoice choice)
        {
            if (lot?.data?.colors == null || lot.data.colors.Length <= 2 || ColorManager._?.wallColorSets == null ||
                paletteIndex < 0 || paletteIndex >= ColorManager._.wallColorSets.Length || choice == null) return;
            ColorSet palette = ColorManager._.wallColorSets[paletteIndex];
            if (palette?.colorSet == null || palette.colorSet.Length == 0) return;
            (byte, byte) primary = lot.data.colors[0];
            (byte, byte) secondary = lot.data.colors[2];
            if (choice.primary >= 0 && choice.primary < palette.colorSet.Length) primary = ((byte)paletteIndex, (byte)choice.primary);
            if (choice.secondary >= 0 && choice.secondary < palette.colorSet.Length) secondary = ((byte)paletteIndex, (byte)choice.secondary);
            lot.data.colors[0] = primary;
            lot.data.colors[2] = secondary;
        }

        private void ApplyCensusColorChoice(Census census, int paletteIndex, int primary, int secondary)
        {
            LotUnit lot = GetCurrentLot(census);
            if (lot?.data?.colors == null || lot.data.colors.Length <= 2 || ColorManager._?.wallColorSets == null ||
                paletteIndex < 0 || paletteIndex >= ColorManager._.wallColorSets.Length) return;
            ColorSet palette = ColorManager._.wallColorSets[paletteIndex];
            if (palette?.colorSet == null || palette.colorSet.Length == 0) return;
            int actualPrimary = primary < 0 || primary >= palette.colorSet.Length ? UnityEngine.Random.Range(0, palette.colorSet.Length) : primary;
            int actualSecondary = secondary < 0 || secondary >= palette.colorSet.Length ? UnityEngine.Random.Range(0, palette.colorSet.Length) : secondary;
            lot.data.colors[0] = ((byte)paletteIndex, (byte)actualPrimary);
            lot.data.colors[2] = ((byte)paletteIndex, (byte)actualSecondary);
            Slider sliderA = CensusColorSliderA?.GetValue(census) as Slider;
            Slider sliderB = CensusColorSliderB?.GetValue(census) as Slider;
            if (sliderA != null) sliderA.SetValueWithoutNotify(actualPrimary);
            if (sliderB != null) sliderB.SetValueWithoutNotify(actualSecondary);
            if (sliderA != null && sliderB != null)
            {
                census.ColorAChanged();
                census.ColorBChanged();
            }
            else census.ChangeMeshColor();
        }

        private void SetConstructionPalette(LotDesigner designer, int paletteIndex)
        {
            if (designer == null || paletteIndex < 0) return;
            string context = ConstructionContext(designer);
            if (!string.IsNullOrEmpty(context))
            {
                contextualConstructionZoneTypes[context] = ZoneType(designer.selectedRCI);
                contextualConstructionPalettes[context] = paletteIndex;
            }
            else constructionPalettes[ZoneType(designer.selectedRCI)] = paletteIndex;
            StoreConstructionTabState(ZoneType(designer.selectedRCI), context,
                GetConstructionStyle(designer.selectedRCI) ?? string.Empty, paletteIndex, GetConstructionColors(designer));
            SaveKeepStyleJson();
        }

        private void SetLotPalette(LotUnit lot, int paletteIndex)
        {
            if (lot?.data == null || lot.data.lotIndex < 0 || paletteIndex < 0) return;
            lotPalettes[lot.data.lotIndex] = paletteIndex;
            SaveKeepStyleJson();
        }

        private void CaptureConstructionPalette(LotDesigner designer)
        {
            if (designer?.colorDropdown != null)
                SetConstructionPalette(designer, designer.colorDropdown.value);
        }

        private void CaptureLotPalette(Census census)
        {
            if (census?.colorPalette != null)
                SetLotPalette(GetCurrentLot(census), census.colorPalette.value);
        }

        private void SyncConstructionPalette(LotDesigner designer, int paletteIndex)
        {
            if (designer == null || designer.colorDropdown == null || ColorManager._?.wallColorSets == null ||
                paletteIndex < 0 || paletteIndex >= ColorManager._.wallColorSets.Length) return;
            if (designer.colorDropdown.value == paletteIndex) return;
            designer.colorDropdown.SetValueWithoutNotify(paletteIndex);
            if (designer.paletteCaption != null) designer.PaletteChanged();
        }

        private void SyncCensusPalette(Census census, int paletteIndex)
        {
            if (census == null || ColorManager._?.wallColorSets == null || paletteIndex < 0 || paletteIndex >= ColorManager._.wallColorSets.Length)
                return;
            if (census.colorPalette != null)
            {
                if (census.colorPalette.value != paletteIndex)
                {
                    census.colorPalette.SetValueWithoutNotify(paletteIndex);
                    census.PaletteChanged(updateMesh: true);
                }
                return;
            }
            ApplyPaletteDirectly(census, paletteIndex);
        }

        private static void ApplyPaletteDirectly(Census census, int paletteIndex)
        {
            LotUnit lot = GetCurrentLot(census);
            if (census == null || lot?.data?.colors == null || lot.data.colors.Length <= 2 ||
                ColorManager._?.wallColorSets == null || paletteIndex < 0 || paletteIndex >= ColorManager._.wallColorSets.Length) return;
            ColorSet palette = ColorManager._.wallColorSets[paletteIndex];
            if (palette?.colorSet == null || palette.colorSet.Length == 0) return;
            int colorA = lot.data.colors[0].Item2;
            int colorB = lot.data.colors[2].Item2;
            if (colorA >= palette.colorSet.Length) colorA = UnityEngine.Random.Range(0, palette.colorSet.Length);
            if (colorB >= palette.colorSet.Length) colorB = UnityEngine.Random.Range(0, palette.colorSet.Length);
            lot.data.colors[0] = ((byte)paletteIndex, (byte)colorA);
            lot.data.colors[2] = ((byte)paletteIndex, (byte)colorB);
            if (census.paletteCaption != null && census.paletteCaption.childCount <= palette.colorSet.Length)
                ColorManager.PaintPaletteRow(census.paletteCaption, palette);
            if (census.palettePreview != null)
            {
                int count = Mathf.Min(census.palettePreview.Length, palette.colorSet.Length);
                for (int i = 0; i < count; i++)
                    if (census.palettePreview[i] != null)
                        census.palettePreview[i].color = ColorManager.EstatatizeWallColor(palette.colorSet[i], lot.estate, isAbandoned: false);
            }
            census.ChangeMeshColor();
        }

        private static void ApplyPaletteToLotData(LotUnit lot, int paletteIndex)
        {
            if (lot?.data?.colors == null || lot.data.colors.Length <= 2 || ColorManager._?.wallColorSets == null ||
                paletteIndex < 0 || paletteIndex >= ColorManager._.wallColorSets.Length) return;
            ColorSet palette = ColorManager._.wallColorSets[paletteIndex];
            if (palette?.colorSet == null || palette.colorSet.Length == 0) return;
            int colorA = lot.data.colors[0].Item2;
            int colorB = lot.data.colors[2].Item2;
            if (colorA >= palette.colorSet.Length) colorA = UnityEngine.Random.Range(0, palette.colorSet.Length);
            if (colorB >= palette.colorSet.Length) colorB = UnityEngine.Random.Range(0, palette.colorSet.Length);
            lot.data.colors[0] = ((byte)paletteIndex, (byte)colorA);
            lot.data.colors[2] = ((byte)paletteIndex, (byte)colorB);
        }

        public void RefreshConstructionUI(LotDesigner designer, LotUnit lot)
        {
            if (!constructionUIs.TryGetValue(designer, out ConstructionUi ui)) return;
            if (IsParkConstruction(designer))
            {
                if (ui.button != null) ui.button.gameObject.SetActive(false);
                return;
            }
            if (ui.button != null && !ui.button.gameObject.activeSelf) ui.button.gameObject.SetActive(true);
            if (designer.colorDropdown != null)
                SyncConstructionPalette(designer, GetConstructionPalette(designer, designer.colorDropdown.value));
            lot = GetConstructionStyleSource(designer, lot);
            if (lot == null) return;
            BuildingSets family;
            try { family = Assets._.GetBuildingSets(lot); }
            catch (Exception) { return; }

            int zoneType = ZoneType(designer.selectedRCI);
            string context = ConstructionContext(designer);
            if (ui.family != family)
            {
                ui.family = family;
                if (!TryGetStyleOptions(lot, ui.ids, ui.labels, ui.groups)) return;
                List<StyleOption> currentOptions = new List<StyleOption>();
                for (int i = 0; i < ui.ids.Count; i++)
                    currentOptions.Add(new StyleOption
                    {
                        id = ui.ids[i], label = ui.labels[i], group = ui.groups[i], index = i, family = family
                    });
                ui.allOptions = BuildStyleOptionsWithVariants(lot, currentOptions, GetStylePreviewEstates(lot));
            }

            string selectedStyleId = GetConstructionStyle(designer.selectedRCI);
            ui.zoneType = zoneType;
            if (!string.Equals(ui.lastSavedContext, context, StringComparison.Ordinal))
            {
                ui.lastSavedContext = context;
                int palette = designer.colorDropdown == null ? GetConstructionPalette(designer, 0) : designer.colorDropdown.value;
                RememberConstructionTab(designer, palette, GetConstructionColors(designer));
            }

            UpdateConstructionLayout(designer, ui);
            if (!string.Equals(ui.displayedChoice, selectedStyleId, StringComparison.Ordinal))
            {
                ui.displayedChoice = selectedStyleId;
                ui.decodedChoice = DecodeChoice(selectedStyleId);
            }
            StyleChoice selectedChoice = ui.decodedChoice;
            List<StyleOption> tooltipStyles = ChoiceTooltipOptions(selectedChoice, ui.allOptions);
            ui.tooltipStyles = tooltipStyles;
            string caption = FormatChoice(selectedChoice, ui.allOptions, true);
            SetButtonText(ui.button, caption);
            if (ui.tooltip == null || ui.tooltipFamily != family || !string.Equals(ui.tooltipChoice, selectedStyleId, StringComparison.Ordinal))
            {
                ui.tooltipFamily = family;
                ui.tooltipChoice = selectedStyleId;
                ui.tooltip = FormatChoice(selectedChoice, ui.allOptions, false);
            }
        }

        public void EnsureConstructionUI(LotDesigner designer)
        {
            if (designer == null || SGModUIResources._ == null) return;
            if (constructionUIs.ContainsKey(designer))
            {
                if (constructionUIs[designer].button != null)
                    constructionUIs[designer].button.gameObject.SetActive(!IsParkConstruction(designer));
                if (IsParkConstruction(designer)) return;
                if (designer.colorDropdown != null)
                    SyncConstructionPalette(designer, GetConstructionPalette(designer, designer.colorDropdown.value));
                return;
            }
            if (IsParkConstruction(designer)) return;
            RectTransform target = designer.colorDropdown == null
                ? designer.paletteCaption as RectTransform
                : designer.colorDropdown.transform as RectTransform;
            if (target == null) return;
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
            Graphic constructionHitGraphic = PrepareConstructionStyleHitTarget(ui.button);
            if (constructionHitGraphic == null) constructionHitGraphic = ui.button.GetComponentInChildren<Graphic>(true);
            if (constructionHitGraphic == null) return;
            ToolTipTrigger constructionTooltip = constructionHitGraphic.gameObject.AddComponent<ToolTipTrigger>();
            constructionTooltip.tooltipID = -2;
            constructionTooltip.targetRect = ui.button.GetComponent<RectTransform>();
            constructionTooltip.detail = () => ui.tooltip ?? "Default";
            styleTooltipOptions[constructionTooltip] = () =>
            {
                StyleChoice choice = DecodeChoice(GetConstructionStyle(designer.selectedRCI));
                List<StyleOption> available = ui.allOptions ?? new List<StyleOption>();
                return ChoiceTooltipOptions(choice, available);
            };
            styleTooltipGroupSelection[constructionTooltip] = () =>
                ChoiceSelections(DecodeChoice(GetConstructionStyle(designer.selectedRCI))).Exists(selection => selection.entireGroup);
            styleTooltipAllVariants.Add(constructionTooltip);
            styleTooltipPalettes[constructionTooltip] = () => new TooltipPaletteState
            {
                paletteIndex = designer.colorDropdown == null ? GetConstructionPalette(designer, 0) : designer.colorDropdown.value,
                primaryColor = GetConstructionColors(designer).primary,
                secondaryColor = GetConstructionColors(designer).secondary
            };
            ui.colorDropdown = target;
            ui.colorPosition = TopLeftPosition(target);
            ui.colorAnchoredPosition = target.anchoredPosition;
            ui.colorCaption = designer.paletteCaption as RectTransform;
            if (ui.colorCaption != null) { ui.captionPosition = TopLeftPosition(ui.colorCaption); ui.captionAnchoredPosition = ui.colorCaption.anchoredPosition; }
            constructionUIs[designer] = ui;
            if (designer.colorDropdown != null)
                SyncConstructionPalette(designer, GetConstructionPalette(designer, designer.colorDropdown.value));
            UpdateConstructionLayout(designer, ui);
        }

        private static Graphic PrepareConstructionStyleHitTarget(Button button)
        {
            if (button == null) return null;
            Graphic hitGraphic = button.targetGraphic;
            if (hitGraphic == null) hitGraphic = button.GetComponent<Image>();
            if (hitGraphic == null) hitGraphic = button.gameObject.AddComponent<Image>();
            if (hitGraphic != null)
            {
                hitGraphic.raycastTarget = true;
                button.targetGraphic = hitGraphic;
            }
            foreach (TMP_Text text in button.GetComponentsInChildren<TMP_Text>(true))
                text.raycastTarget = false;
            button.transform.SetAsLastSibling();
            return hitGraphic;
        }

        private static bool IsParkConstruction(LotDesigner designer)
        {
            return designer != null && (LotTool._ != null && LotTool._.park ||
                designer.selectedRCI == RCI.S && designer.selectedService == ServiceType.Park);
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
                styleTooltipOptions[lotTooltip] = () => censusTooltipStyles.TryGetValue(census, out List<StyleOption> options) ? options : null;
                styleTooltipGroupSelection[lotTooltip] = () =>
                {
                    LotUnit currentLot = GetCurrentLot(census);
                    return currentLot != null && keepStyles.TryGetValue(currentLot.data.lotIndex, out string saved) && DecodeChoice(saved)?.entireGroup == true;
                };
                styleTooltipPalettes[lotTooltip] = () =>
                {
                    LotUnit currentLot = GetCurrentLot(census);
                    if (currentLot == null) return null;
                    int paletteIndex = census.colorPalette != null ? census.colorPalette.value :
                        (lotPalettes.TryGetValue(currentLot.data.lotIndex, out int savedPalette) ? savedPalette : 0);
                    ColorChoice colors = GetColorsFromLot(currentLot, paletteIndex);
                    return new TooltipPaletteState { paletteIndex = paletteIndex, primaryColor = colors.primary, secondaryColor = colors.secondary };
                };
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

        private static void PreserveCensusPaletteColors(Census census)
        {
            LotUnit lot = GetCurrentLot(census);
            if (census == null || lot?.data?.colors == null || lot.data.colors.Length <= 2 || census.colorPalette == null ||
                ColorManager._?.wallColorSets == null) return;

            int paletteIndex = census.colorPalette.value;
            if (paletteIndex < 0 || paletteIndex >= ColorManager._.wallColorSets.Length) return;
            ColorSet palette = ColorManager._.wallColorSets[paletteIndex];
            if (palette == null || palette.colorSet == null || palette.colorSet.Length == 0) return;
            if (lot.data.colors[0].Item1 == paletteIndex && lot.data.colors[2].Item1 == paletteIndex) return;

            int colorA = lot.data.colors[0].Item2;
            int colorB = lot.data.colors[2].Item2;
            if (colorA >= palette.colorSet.Length) colorA = UnityEngine.Random.Range(0, palette.colorSet.Length);
            if (colorB >= palette.colorSet.Length) colorB = UnityEngine.Random.Range(0, palette.colorSet.Length);

            if (census.sliderColorA != null)
                census.sliderColorA.SetValueWithoutNotify(colorA);
            else
                lot.data.colors[0] = ((byte)paletteIndex, (byte)colorA);
            if (census.sliderColorB != null)
                census.sliderColorB.SetValueWithoutNotify(colorB);
            else
                lot.data.colors[2] = ((byte)paletteIndex, (byte)colorB);
        }

        private static List<string> PaletteNames()
        {
            List<string> names = new List<string>();
            if (ColorManager._?.wallColorSets == null) return names;
            foreach (ColorSet set in ColorManager._.wallColorSets)
                names.Add(set == null || string.IsNullOrEmpty(set.paletteName) ? "Color scheme" : set.paletteName);
            return names;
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
            if (designer == null || ui == null || ui.layoutConfigured || ui.button == null || ui.colorDropdown == null) return;
            RectTransform target = ui.colorDropdown;
            if (target == null || target.rect.width <= 0 || target.rect.height <= 0) return;
            float rowHeight = Mathf.Max(64, target.rect.height);
            target.anchoredPosition = ui.colorAnchoredPosition + Vector2.down * (rowHeight * 0.5f);
            if (ui.colorCaption != null && ui.colorCaption != target && !ui.colorCaption.IsChildOf(target))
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
                new StyleOption { label = "Default", group = "Default", isDefault = true }
            };
            if (ui.allOptions != null) options.AddRange(ui.allOptions);

            LotUnit sourceLot = GetConstructionStyleSource(designer, null);
            List<EstateType> previewEstates = GetStylePreviewEstates(sourceLot);
            EstateType selectedEstate = sourceLot == null ? EstateUtils.GetDefaultEstate(designer.selectedRCI) : sourceLot.estate;

            int livePalette = designer.colorDropdown == null ? 0 : designer.colorDropdown.value;
            int selectedPalette = designer.colorDropdown == null ? GetConstructionPalette(designer, livePalette) : livePalette;
            ColorChoice selectedColors = GetConstructionColors(designer);
            SetConstructionPalette(designer, selectedPalette);
            SyncConstructionPalette(designer, selectedPalette);
            RememberConstructionTab(designer, selectedPalette, selectedColors);
            OpenStylePicker("Building Styles", options, option =>
            {
                SetConstructionPalette(designer, selectedPalette);
                SyncConstructionPalette(designer, selectedPalette);
                SetConstructionStyle(designer.selectedRCI, option.isDefault ? null : EncodeChoice(option.id, option.group, option.entireGroup));
                RefreshConstructionUI(designer, null);
            }, DecodeChoice(GetConstructionStyle(designer.selectedRCI)), selectedPalette, palette =>
            {
                selectedPalette = palette;
                SetConstructionPalette(designer, palette);
                SyncConstructionPalette(designer, palette);
            }, primaryColor: selectedColors.primary, secondaryColor: selectedColors.secondary,
                colorsChanged: (primary, secondary, apply) => SetConstructionColors(designer, primary, secondary),
                previewEstates: previewEstates, selectedEstate: selectedEstate,
                selectedHeight: sourceLot == null ? BuildingHeight.Any : GetLotBuildingHeight(sourceLot),
                commitChoice: choice =>
                {
                    SetConstructionPalette(designer, selectedPalette);
                    SyncConstructionPalette(designer, selectedPalette);
                    SetConstructionStyle(designer.selectedRCI, EncodeChoice(choice));
                    RefreshConstructionUI(designer, null);
                });
        }

        private void OpenCensusStylePicker(Census census)
        {
            LotUnit lot = GetCurrentLot(census);
            if (lot == null || !TryGetStyleOptions(lot, out List<StyleOption> options)) return;
            List<EstateType> previewEstates = GetStylePreviewEstates(lot);
            options = BuildStyleOptionsWithVariants(lot, options, previewEstates);
            if (!options.Exists(option => option.isDefault))
                options.Insert(0, new StyleOption { label = "Default", group = "Default", isDefault = true });

            Dictionary<string, string> idsByDisplayKey = new Dictionary<string, string>();
            Dictionary<string, int> indexesByDisplayKey = new Dictionary<string, int>();
            foreach (StyleOption style in options)
            {
                if (style.isDefault) continue;
                string key = StyleDisplayKey(style.group, style.label);
                idsByDisplayKey[key] = style.id;
                indexesByDisplayKey[key] = style.index;
            }

            string currentChoice = keepStyles.TryGetValue(lot.data.lotIndex, out string storedChoice)
                ? storedChoice
                : (TryGetCurrentStyleId(lot, out string currentStyleId) ? ChoiceForStyle(lot, currentStyleId) : null);
            int currentPalette = census.colorPalette != null ? census.colorPalette.value :
                (lot.data.colors != null && lot.data.colors.Length > 0 ? lot.data.colors[0].Item1 : 0);
            int selectedPalette = census.colorPalette != null ? currentPalette :
                (lotPalettes.TryGetValue(lot.data.lotIndex, out int savedPalette) ? savedPalette : currentPalette);
            SetLotPalette(lot, selectedPalette);
            SyncCensusPalette(census, selectedPalette);
            ColorChoice displayedColors = GetColorsFromLot(lot, selectedPalette);
            SetLotColors(lot, displayedColors.primary, displayedColors.secondary);
            SaveKeepStyleJson();
            StyleChoice openingChoice = DecodeChoice(currentChoice);
            OpenStylePicker("Lot Styles", options, option =>
            {
                if (option.isDefault)
                {
                    keepStyles.Remove(lot.data.lotIndex);
                    SaveKeepStyleJson();
                    RefreshCensusUI(census);
                    return;
                }
                StyleOption selected = option;
                if (option.entireGroup)
                {
                    List<StyleOption> groupStyles = new List<StyleOption>();
                    foreach (StyleOption candidate in options)
                    {
                        if (candidate.group != option.group || candidate.index < 0) continue;
                        StyleOption applicable = GetStyleVariant(candidate, lot.estate, GetLotBuildingHeight(lot));
                        if (applicable != null) groupStyles.Add(applicable);
                    }
                    if (groupStyles.Count == 0) return;
                    if (TryGetCurrentStyleId(lot, out string currentStyleId))
                    {
                        StyleOption currentInGroup = groupStyles.Find(candidate => candidate.id == currentStyleId);
                        if (currentInGroup != null)
                        {
                            keepStyles[lot.data.lotIndex] = EncodeChoice(currentInGroup.id, option.group, true);
                            SetLotPalette(lot, selectedPalette);
                            SaveKeepStyleJson();
                            RefreshCensusUI(census);
                            return;
                        }
                    }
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
                SetLotPalette(lot, selectedPalette);
                SaveKeepStyleJson();
                RefreshCensusUI(census);
            }, DecodeChoice(currentChoice), selectedPalette, palette =>
            {
                selectedPalette = palette;
                SetLotPalette(lot, palette);
                SyncCensusPalette(census, palette);
            }, primaryColor: displayedColors.primary, secondaryColor: displayedColors.secondary,
                colorsChanged: (primary, secondary, apply) =>
                {
                    SetLotColors(lot, primary, secondary);
                    if (apply) ApplyCensusColorChoice(census, selectedPalette, primary, secondary);
                }, showRandom: true, randomGroup: () =>
                {
                    if (lot.data.set == null || lot.data.set.Length == 0) return;
                    List<StyleSelection> selections = ChoiceSelections(openingChoice);
                    bool preserveGroup = selections.Count == 1 && selections[0].entireGroup;
                    List<StyleOption> candidates = preserveGroup
                        ? ResolveChoiceOptions(openingChoice, options, lot)
                        : GetDefaultStyleOptions(options, lot);
                    if (candidates.Count == 0) candidates = GetDefaultStyleOptions(options, lot);
                    if (candidates.Count == 0) return;
                    StyleOption randomStyle = candidates[UnityEngine.Random.Range(0, candidates.Count)];
                    if (!TryApplyStyle(lot, randomStyle.id)) return;
                    keepStyles[lot.data.lotIndex] = preserveGroup
                        ? EncodeChoice(openingChoice)
                        : EncodeChoice(randomStyle.id, randomStyle.group, false);
                    World._.StartCoroutine(census.RebuildBuildingMesh(lot));
                    SaveKeepStyleJson();
                    RefreshCensusUI(census);
                }, previewEstates: previewEstates, selectedEstate: lot.estate,
                selectedHeight: GetLotBuildingHeight(lot),
                commitChoice: choice => CommitCensusStyleChoice(census, lot, options, choice, selectedPalette));
        }

        private void CommitCensusStyleChoice(Census census, LotUnit lot, List<StyleOption> options, StyleChoice choice, int palette)
        {
            if (census == null || lot == null || lot.data.set == null || lot.data.set.Length == 0) return;
            List<StyleOption> candidates = ResolveChoiceOptions(choice, options, lot);
            if (candidates.Count == 0) candidates = GetDefaultStyleOptions(options, lot);
            if (candidates.Count == 0) return;

            StyleOption selected = candidates[UnityEngine.Random.Range(0, candidates.Count)];
            int lotIndex = lot.data.lotIndex;
            bool hadPreviousChoice = keepStyles.TryGetValue(lotIndex, out string previousChoice);
            string encodedChoice = EncodeChoice(choice);
            committingStyleChoices.Add(lotIndex);
            if (string.IsNullOrEmpty(encodedChoice)) keepStyles.Remove(lotIndex);
            else keepStyles[lotIndex] = encodedChoice;
            if (!TryApplyStyle(lot, selected.id))
            {
                committingStyleChoices.Remove(lotIndex);
                if (hadPreviousChoice) keepStyles[lotIndex] = previousChoice;
                else keepStyles.Remove(lotIndex);
                return;
            }
            SetLotPalette(lot, palette);
            SaveKeepStyleJson();
            RefreshCensusUI(census);
            World._.StartCoroutine(RebuildCensusStylePreservingChoice(census, lot, lotIndex));
        }

        private System.Collections.IEnumerator RebuildCensusStylePreservingChoice(Census census, LotUnit lot, int lotIndex)
        {
            try
            {
                yield return census.RebuildBuildingMesh(lot);
            }
            finally
            {
                committingStyleChoices.Remove(lotIndex);
            }
        }

        private static string StyleDisplayKey(string group, string styleName)
        {
            return (group ?? string.Empty) + "\u001f" + (styleName ?? string.Empty);
        }

        private void OpenStylePicker(string title, List<StyleOption> options, Action<StyleOption> select, StyleChoice selectedChoice = null,
            int paletteIndex = 0, Action<int> paletteChanged = null, int primaryColor = -1, int secondaryColor = -1,
            Action<int, int, bool> colorsChanged = null, bool showRandom = false, Action randomGroup = null,
            List<EstateType> previewEstates = null, EstateType? selectedEstate = null,
            BuildingHeight? selectedHeight = null, Action<StyleChoice> commitChoice = null)
        {
            CloseStylePicker();

            StylePicker picker = new StylePicker
            {
                options = options,
                select = select,
                selectedChoice = selectedChoice,
                draftChoice = CloneChoice(selectedChoice),
                multiSelect = persistentData == null ? multiSelectEnabled : persistentData.multiSelectEnabled,
                groupTooltipsEnabled = groupTooltipsEnabled,
                commitChoice = commitChoice,
                paletteIndex = paletteIndex,
                paletteChanged = paletteChanged,
                primaryColor = primaryColor,
                secondaryColor = secondaryColor,
                colorsChanged = colorsChanged,
                showRandom = showRandom,
                randomGroup = randomGroup,
                previewEstates = previewEstates ?? new List<EstateType>(),
                incomeFilter = null,
                selectionEstate = selectedEstate ?? default,
                selectionHeight = selectedHeight ?? BuildingHeight.Any
            };
            RectTransform screen = SGModUIResources._.parent;
            float windowWidth = screen == null || screen.rect.width < 1200 ? 1800 : Mathf.Min(1800, screen.rect.width - 96);
            float windowHeight = screen == null || screen.rect.height < 1200 ? 2160 : screen.rect.height;
            RectTransform content;
            picker.baseTitle = title;
            string initialTitle = BuildStylePickerTitle(title, PickerChoice(picker), options, picker.previewEstates, picker.selectionEstate);
            RectTransform window = null;
            window = SGModUIResources._.CreateWindow(initialTitle, windowWidth, windowHeight, out content, () =>
            {
                if (window != null) CaptureStylePickerPosition(window);
                UnregisterStylePickerTooltips(picker);
                if (ReferenceEquals(stylePicker, picker)) stylePicker = null;
            });
            picker.window = window.gameObject;
            foreach (TMP_Text label in window.GetComponentsInChildren<TMP_Text>(true))
                if (string.Equals(label.text, initialTitle, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(label.text, title, StringComparison.OrdinalIgnoreCase))
                {
                    picker.titleText = label;
                    break;
                }
            RectTransform titleBar = window.Find("Title") as RectTransform;
            Button closeButton = titleBar == null ? null : titleBar.GetComponentInChildren<Button>(true);
            RectTransform closeRect = closeButton == null ? null : closeButton.transform as RectTransform;
            if (titleBar != null && closeRect != null)
            {
                const float groupTooltipsButtonWidth = 280f;
                float groupTooltipsX = closeRect.anchoredPosition.x - groupTooltipsButtonWidth - 12f;
                if (picker.titleText != null)
                {
                    RectTransform titleRect = picker.titleText.rectTransform;
                    titleRect.sizeDelta = new Vector2(Mathf.Max(0f, groupTooltipsX - titleRect.anchoredPosition.x - 16f), titleRect.sizeDelta.y);
                }
                picker.groupTooltipsButton = SGModUIResources._.CreateButton(titleBar, "Groups' Tooltips",
                    groupTooltipsX, -closeRect.anchoredPosition.y, groupTooltipsButtonWidth, closeRect.rect.height, () =>
                    {
                        picker.groupTooltipsEnabled = !picker.groupTooltipsEnabled;
                        groupTooltipsEnabled = picker.groupTooltipsEnabled;
                        if (persistentData == null) persistentData = new StyleGroupSettings();
                        persistentData.groupTooltipsEnabled = groupTooltipsEnabled;
                        SaveKeepStyleJson();
                        UpdateGroupTooltipsButton(picker);
                        RebuildStylePicker(picker, scrollSelectedStyle: false);
                    }, 24f);
                picker.groupTooltipsButton.name = "Keep Style Group Tooltips";
                UpdateGroupTooltipsButton(picker);
            }
            picker.availableWidth = windowWidth - 96;
            if (hasStylePickerPosition && screen != null)
                window.anchoredPosition = new Vector2(stylePickerPosition.x * screen.rect.width, stylePickerPosition.y * screen.rect.height);
            stylePicker = picker;
            bool addedGroupDefaults = false;
            foreach (StyleOption option in options)
            {
                if (option.isDefault) continue;
                if (picker.collapsed.ContainsKey(option.group)) continue;
                if (!collapsedStyleGroups.TryGetValue(option.group, out bool collapsed))
                {
                    collapsed = true;
                    collapsedStyleGroups[option.group] = collapsed;
                    addedGroupDefaults = true;
                }
                picker.collapsed[option.group] = collapsed;
            }
            if (addedGroupDefaults) SaveKeepStyleJson();
            bool hasDefault = options.Exists(option => option.isDefault);
            if (hasDefault)
            {
                picker.defaultButton = SGModUIResources._.CreateButton(content, "Default", 0, 0, 260, 64, () =>
                {
                    picker.select?.Invoke(new StyleOption { label = "Default", group = "Default", isDefault = true });
                    CloseStylePicker();
                });
                picker.defaultButton.name = "Keep Style Default";
            }
            picker.selectAllButton = SGModUIResources._.CreateButton(content, "All", 0, 0, 124, 64, () => SetAllStyleChoices(picker, true));
            picker.selectNoneButton = SGModUIResources._.CreateButton(content, "None", 136, 0, 124, 64, () => SetAllStyleChoices(picker, false));
            picker.selectAllButton.name = "Keep Style Select All";
            picker.selectNoneButton.name = "Keep Style Select None";
            Button collapseAll = SGModUIResources._.CreateButton(content, "Collapse all", 280, 0, 300, 64, () => SetAllStyleGroups(picker, true));
            Button expandAll = SGModUIResources._.CreateButton(content, "Expand all", 600, 0, 300, 64, () => SetAllStyleGroups(picker, false));
            collapseAll.name = "Keep Style Collapse All";
            expandAll.name = "Keep Style Expand All";
            picker.multiSelectButton = SGModUIResources._.CreateButton(content, "Multiselect", 920, 0, 260, 64, () =>
            {
                picker.multiSelect = !picker.multiSelect;
                SetMultiSelectEnabled(picker.multiSelect);
                picker.draftChoice = CloneChoice(picker.selectedChoice);
                UpdateMultiSelectControls(picker);
                RebuildStylePicker(picker);
            });
            picker.multiSelectButton.name = "Keep Style Multiselect";
            float controlsX = 1200;
            float heightFilterX = CreateStylePreviewVariantSelector(picker, content, controlsX);
            CreateStyleHeightFilterSelector(picker, content, heightFilterX + 12f);
            CreateStylePickerPalette(picker, content);
            Canvas.ForceUpdateCanvases();
            float buttonY = Mathf.Max(0, content.rect.height - 80f);
            float buttonX = Mathf.Max(0, (content.rect.width - 560f) * .5f);
            picker.okButton = SGModUIResources._.CreateButton(content, "OK", buttonX, buttonY, 260, 64, () =>
            {
                if (!picker.multiSelect) return;
                picker.commitChoice?.Invoke(CloneChoice(picker.draftChoice));
                CloseStylePicker();
            });
            picker.cancelButton = SGModUIResources._.CreateButton(content, "Cancel", buttonX + 300, buttonY, 260, 64, CloseStylePicker);
            picker.okButton.name = "Keep Style Multiselect OK";
            picker.cancelButton.name = "Keep Style Multiselect Cancel";
            picker.scroll = SGModUIResources._.CreateScrollList(content, 0, 246, windowWidth - 96, windowHeight - 500, out picker.rows);
            UpdateMultiSelectControls(picker);
            RebuildStylePicker(picker);
        }

        private static void UpdateMultiSelectControls(StylePicker picker)
        {
            if (picker == null) return;
            if (picker.multiSelectButton?.targetGraphic != null)
                picker.multiSelectButton.targetGraphic.color = picker.multiSelect ? new Color(1f, .72f, .28f, 1f) : Color.white;
            if (picker.defaultButton != null) picker.defaultButton.gameObject.SetActive(!picker.multiSelect);
            if (picker.selectAllButton != null) picker.selectAllButton.gameObject.SetActive(picker.multiSelect);
            if (picker.selectNoneButton != null) picker.selectNoneButton.gameObject.SetActive(picker.multiSelect);
            if (picker.okButton != null) picker.okButton.gameObject.SetActive(picker.multiSelect);
            if (picker.cancelButton != null) picker.cancelButton.gameObject.SetActive(picker.multiSelect);
            if (picker.randomButton != null) picker.randomButton.interactable = !picker.multiSelect;
        }

        private static void UpdateGroupTooltipsButton(StylePicker picker)
        {
            if (picker?.groupTooltipsButton?.targetGraphic == null) return;
            picker.groupTooltipsButton.targetGraphic.color = picker.groupTooltipsEnabled
                ? new Color(1f, .72f, .28f, 1f) : Color.white;
        }

        private static string BuildStylePickerTitle(string baseTitle, StyleChoice choice, List<StyleOption> options,
            List<EstateType> previewEstates, EstateType fallbackEstate)
        {
            List<StyleSelection> selections = ChoiceSelections(choice);
            if (selections.Count == 0 || options == null) return baseTitle;

            List<EstateType> estates = previewEstates == null ? new List<EstateType>() : new List<EstateType>(previewEstates);
            if (estates.Count == 0) estates.Add(fallbackEstate);
            BuildingHeight[] heights = { BuildingHeight.House, BuildingHeight.MidRise, BuildingHeight.HighRise, BuildingHeight.Any };
            HashSet<EstateType> foundEstates = new HashSet<EstateType>();
            HashSet<BuildingHeight> foundHeights = new HashSet<BuildingHeight>();

            foreach (StyleOption option in options)
            {
                if (option == null || option.isDefault) continue;
                bool selected = selections.Exists(selection =>
                    selection.entireGroup
                        ? string.Equals(selection.group, option.group, StringComparison.Ordinal)
                        : string.Equals(selection.group, option.group, StringComparison.Ordinal) &&
                          string.Equals(selection.label, option.label, StringComparison.Ordinal));
                if (!selected) continue;

                foreach (EstateType estate in estates)
                    foreach (BuildingHeight height in heights)
                    {
                        StyleOption variant = GetStyleVariant(option, estate, height);
                        if (variant == null) continue;
                        foundEstates.Add(variant.estate);
                        foundHeights.Add(variant.height);
                    }
            }

            List<string> incomeLabels = new List<string>();
            foreach (EstateType estate in estates)
                if (foundEstates.Contains(estate)) incomeLabels.Add(StyleVariantLabel(estate, estates));
            List<string> heightLabels = new List<string>();
            foreach (BuildingHeight height in new[] { BuildingHeight.House, BuildingHeight.MidRise, BuildingHeight.HighRise, BuildingHeight.Any })
                if (foundHeights.Contains(height)) heightLabels.Add(HeightFilterLabel(height).ToLowerInvariant());

            StringBuilder suffix = new StringBuilder();
            if (incomeLabels.Count > 0) suffix.Append(" - ").Append(string.Join(", ", incomeLabels));
            if (heightLabels.Count > 0) suffix.Append(" - ").Append(string.Join(", ", heightLabels));
            return baseTitle + suffix;
        }

        private static void UpdateStylePickerTitle(StylePicker picker)
        {
            if (picker?.titleText == null) return;
            picker.titleText.text = BuildStylePickerTitle(picker.baseTitle, PickerChoice(picker), picker.options,
                picker.previewEstates, picker.selectionEstate);
        }

        private static StyleChoice PickerChoice(StylePicker picker)
        {
            return picker == null ? null : picker.multiSelect ? picker.draftChoice : picker.selectedChoice;
        }

        private void SetAllStyleChoices(StylePicker picker, bool selectAll)
        {
            if (picker == null || !picker.multiSelect) return;
            StyleChoice choice = new StyleChoice();
            if (selectAll)
            {
                HashSet<string> groups = new HashSet<string>(StringComparer.Ordinal);
                foreach (StyleOption option in picker.options)
                    if (!option.isDefault && !string.IsNullOrEmpty(option.group) && groups.Add(option.group))
                        choice.selections.Add(new StyleSelection { group = option.group, entireGroup = true });
            }
            picker.draftChoice = choice;
            RebuildStylePicker(picker);
        }

        private float CreateStylePreviewVariantSelector(StylePicker picker, RectTransform content, float x)
        {
            if (picker?.previewEstates == null || picker.previewEstates.Count < 2 || content == null) return x;
            int count = picker.previewEstates.Count;
            float width = count == 3 ? 68 : 132;
            float gap = 8;
            for (int i = 0; i < count; i++)
            {
                int index = i;
                EstateType estate = picker.previewEstates[i];
                string label = StyleVariantLabel(estate, picker.previewEstates);
                Button button = SGModUIResources._.CreateButton(content, count == 3 ? string.Empty :
                    (i == 0 ? "Simple" : "Advanced"), x + i * (width + gap), 0, width, 64, () =>
                {
                    picker.incomeFilter = picker.incomeFilter.HasValue && picker.incomeFilter.Value == estate
                        ? (EstateType?)null : estate;
                    UpdateStylePreviewVariantSelector(picker);
                    RebuildStylePicker(picker, false);
                });
                button.name = "Keep Style Preview Variant " + label;
                picker.estateButtons[estate] = button;
                if (count == 3)
                {
                    Sprite iconSprite = GetIncomeClassIcon(index);
                    if (iconSprite != null) CreateIncomeClassIcon(button.transform, iconSprite);
                    TMP_Text text = button.GetComponentInChildren<TMP_Text>(true);
                    if (text != null) text.text = string.Empty;
                }
            }
            UpdateStylePreviewVariantSelector(picker);
            return x + count * (width + gap);
        }

        private static void UpdateStylePreviewVariantSelector(StylePicker picker)
        {
            if (picker?.estateButtons == null) return;
            foreach (KeyValuePair<EstateType, Button> pair in picker.estateButtons)
            {
                Button button = pair.Value;
                if (button == null) continue;
                bool active = picker.incomeFilter.HasValue && picker.incomeFilter.Value == pair.Key;
                Outline outline = button.GetComponent<Outline>();
                if (active && outline == null) outline = button.gameObject.AddComponent<Outline>();
                if (outline == null) continue;
                outline.enabled = active;
                outline.effectColor = new Color(1f, .72f, .28f, 1f);
                outline.effectDistance = new Vector2(3f, 3f);
                outline.useGraphicAlpha = false;
            }
        }

        private void CreateStyleHeightFilterSelector(StylePicker picker, RectTransform content, float x)
        {
            if (picker == null || content == null) return;
            const float width = 68f;
            const float gap = 4f;
            Array heights = Enum.GetValues(typeof(BuildingHeight));
            int buttonIndex = 0;
            for (int i = 0; i < heights.Length; i++)
            {
                BuildingHeight height = (BuildingHeight)heights.GetValue(i);
                if (height == BuildingHeight.Any) continue;
                Button button = SGModUIResources._.CreateButton(content, string.Empty,
                    x + buttonIndex++ * (width + gap), 0, width, 64, () =>
                    {
                        picker.heightFilter = picker.heightFilter.HasValue && picker.heightFilter.Value == height
                            ? (BuildingHeight?)null : height;
                        UpdateStyleHeightFilterSelector(picker);
                        RebuildStylePicker(picker, false);
                    });
                button.name = "Keep Style Height Filter " + height;
                Image icon = SGModUIResources._.CreateImage(button.transform as RectTransform,
                    GetHeightFilterIcon(height), 8, 8, 52, 48);
                icon.name = "Keep Style Height Icon " + height;
                icon.raycastTarget = false;
                icon.preserveAspect = true;
                ToolTipTrigger tooltip = button.gameObject.AddComponent<ToolTipTrigger>();
                tooltip.tooltipID = -2;
                tooltip.targetRect = button.transform as RectTransform;
                tooltip.detail = () => HeightFilterLabel(height);
                picker.heightButtons[height] = button;
            }
            UpdateStyleHeightFilterSelector(picker);
        }

        private static void UpdateStyleHeightFilterSelector(StylePicker picker)
        {
            if (picker?.heightButtons == null) return;
            foreach (KeyValuePair<BuildingHeight, Button> pair in picker.heightButtons)
            {
                Button button = pair.Value;
                if (button == null) continue;
                bool active = picker.heightFilter.HasValue && picker.heightFilter.Value == pair.Key;
                Outline outline = button.GetComponent<Outline>();
                if (active && outline == null) outline = button.gameObject.AddComponent<Outline>();
                if (outline == null) continue;
                outline.enabled = active;
                outline.effectColor = new Color(1f, .72f, .28f, 1f);
                outline.effectDistance = new Vector2(3f, 3f);
                outline.useGraphicAlpha = false;
            }
        }

        private static string HeightFilterLabel(BuildingHeight height)
        {
            switch (height)
            {
                case BuildingHeight.House: return "House";
                case BuildingHeight.MidRise: return "Mid-rise";
                case BuildingHeight.HighRise: return "High-rise";
                default: return "Any height";
            }
        }

        private static Sprite GetHeightFilterIcon(BuildingHeight height)
        {
            if (heightFilterIcons.TryGetValue(height, out Sprite cached) && cached != null) return cached;
            const int size = 64;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Keep Style Height Icon " + height,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear
            };
            Color clear = new Color(0, 0, 0, 0);
            Color ink = new Color(.95f, .72f, .34f, 1f);
            Color glass = new Color(.08f, .18f, .2f, 1f);
            Color[] pixels = new Color[size * size];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = clear;
            Action<int, int, int, int, Color> rect = (left, bottom, right, top, color) =>
            {
                for (int py = Mathf.Max(0, bottom); py < Mathf.Min(size, top); py++)
                    for (int px = Mathf.Max(0, left); px < Mathf.Min(size, right); px++)
                        pixels[py * size + px] = color;
            };
            Action<int, int, int, int> building = (left, bottom, right, top) =>
            {
                rect(left, bottom, right, top, ink);
                for (int py = bottom + 5; py < top - 3; py += 10)
                    for (int px = left + 4; px < right - 3; px += 9)
                        rect(px, py, Mathf.Min(px + 4, right - 2), Mathf.Min(py + 5, top - 2), glass);
            };
            if (height == BuildingHeight.House)
            {
                rect(14, 18, 50, 42, ink);
                for (int px = 10; px < 54; px++)
                {
                    int roofY = 42 + Mathf.RoundToInt((px <= 32 ? px - 10 : 54 - px) * .55f);
                    rect(px, roofY, px + 1, roofY + 3, ink);
                }
                rect(28, 18, 36, 32, glass);
            }
            else if (height == BuildingHeight.MidRise) building(18, 10, 46, 52);
            else if (height == BuildingHeight.HighRise) building(21, 6, 43, 58);
            else
            {
                building(8, 11, 24, 42);
                building(25, 6, 41, 53);
                building(42, 14, 57, 38);
            }
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            Sprite sprite = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(.5f, .5f), size);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            heightFilterIcons[height] = sprite;
            return sprite;
        }

        private static Sprite GetIncomeClassIcon(int index)
        {
            LotDesigner designer = LotTool._ == null ? null : LotTool._.lotDesigner;
            Button source = designer == null ? null : index == 0 ? designer.M : index == 1 ? designer.MM : designer.MMM;
            if (source == null) return null;
            foreach (Image image in source.GetComponentsInChildren<Image>(true))
            {
                if (image == null || image.transform == source.transform || image.sprite == null) continue;
                if (designer != null && (image.sprite == designer.sprite_ON || image.sprite == designer.sprite_OFF)) continue;
                return image.sprite;
            }
            Sprite rootSprite = source.image == null ? null : source.image.sprite;
            if (rootSprite == null || designer != null && (rootSprite == designer.sprite_ON || rootSprite == designer.sprite_OFF)) return null;
            return rootSprite;
        }

        private static void CreateIncomeClassIcon(Transform parent, Sprite sprite)
        {
            GameObject iconObject = new GameObject("Income class icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            iconObject.transform.SetParent(parent, false);
            RectTransform rect = iconObject.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(.5f, .5f);
            rect.anchorMax = new Vector2(.5f, .5f);
            rect.pivot = new Vector2(.5f, .5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(48f, 48f);
            Image icon = iconObject.GetComponent<Image>();
            icon.sprite = sprite;
            icon.preserveAspect = true;
            icon.raycastTarget = false;
            icon.color = Color.white;
        }

        private void RegisterStylePickerTooltip(ToolTipTrigger trigger, StylePicker picker,
            Func<List<StyleOption>> options, Func<bool> groupSelection, string label, bool allVariants = false)
        {
            if (trigger == null || picker == null) return;
            trigger.tooltipID = -2;
            trigger.targetRect = trigger.transform as RectTransform;
            trigger.detail = () => label;
            picker.tooltipTriggers.Add(trigger);
            styleTooltipOptions[trigger] = options;
            styleTooltipGroupSelection[trigger] = groupSelection;
            if (allVariants) styleTooltipAllVariants.Add(trigger);
            styleTooltipPalettes[trigger] = () => new TooltipPaletteState
            {
                paletteIndex = picker.paletteIndex,
                primaryColor = picker.primaryColor,
                secondaryColor = picker.secondaryColor
            };
        }

        private void CaptureStylePickerPosition(RectTransform window)
        {
            if (window == null) return;
            RectTransform screen = SGModUIResources._ == null ? null : SGModUIResources._.parent;
            if (screen == null || screen.rect.width <= 0 || screen.rect.height <= 0) return;
            stylePickerPosition = new Vector2(window.anchoredPosition.x / screen.rect.width, window.anchoredPosition.y / screen.rect.height);
            hasStylePickerPosition = true;
            SaveKeepStyleJson();
        }

        private void CreateStylePickerPalette(StylePicker picker, RectTransform content)
        {
            List<string> names = PaletteNames();
            if (picker == null || content == null || names.Count == 0) return;
            picker.paletteIndex = Mathf.Clamp(picker.paletteIndex, 0, names.Count - 1);
            float comboWidth = Mathf.Min(827, Mathf.Max(320, picker.availableWidth - 280));
            picker.paletteDropdown = SGModUIResources._.CreateDropdown(content, names, picker.paletteIndex, 0, 120,
                comboWidth, selected =>
                {
                    picker.paletteIndex = selected;
                    ColorSet selectedSet = ColorManager._.wallColorSets[selected];
                    if (selectedSet?.colorSet == null || picker.primaryColor >= selectedSet.colorSet.Length) picker.primaryColor = -1;
                    if (selectedSet?.colorSet == null || picker.secondaryColor >= selectedSet.colorSet.Length) picker.secondaryColor = -1;
                    PaintStylePickerPalette(picker);
                    picker.paletteChanged?.Invoke(selected);
                    UpdatePaletteColorSliders(picker);
                    picker.colorsChanged?.Invoke(picker.primaryColor, picker.secondaryColor, true);
                    RebuildStylePicker(picker);
                });
            picker.paletteDropdown.name = "Keep Style Palette Selector";
            RectTransform dropdownRect = picker.paletteDropdown.transform as RectTransform;
            if (dropdownRect != null)
            {
                Vector2 size = dropdownRect.sizeDelta;
                size.y = 64;
                dropdownRect.sizeDelta = size;
            }
            if (picker.paletteDropdown.template != null)
            {
                Vector2 templateSize = picker.paletteDropdown.template.sizeDelta;
                templateSize.y = 512;
                picker.paletteDropdown.template.sizeDelta = templateSize;
                Vector2 anchorMax = picker.paletteDropdown.template.anchorMax;
                anchorMax.x = 1f;
                picker.paletteDropdown.template.anchorMax = anchorMax;
            }

            picker.paletteCaption = CreatePalettePanel(picker.paletteDropdown.transform, "Keep Style Palette Caption");
            if (picker.paletteDropdown.captionText != null)
                ComposePalettePanel(picker.paletteCaption, picker.paletteIndex, picker.paletteDropdown.captionText);
            picker.primaryTrack = CreatePaletteColorSlider(picker, content, true, comboWidth, 101);
            picker.secondaryTrack = CreatePaletteColorSlider(picker, content, false, comboWidth, 203);
            UpdatePaletteColorSliders(picker);
            float controlsX = comboWidth + 16;
            Button dice = SGModUIResources._.CreateButton(content, "", controlsX, 120, 76, 64, () =>
            {
                if (ColorManager._?.wallColorSets == null || picker.paletteIndex < 0 || picker.paletteIndex >= ColorManager._.wallColorSets.Length) return;
                ColorSet currentPalette = ColorManager._.wallColorSets[picker.paletteIndex];
                int count = currentPalette?.colorSet?.Length ?? 0;
                if (count <= 0) return;
                SetPickerColors(picker, UnityEngine.Random.Range(0, count), UnityEngine.Random.Range(0, count), true);
            });
            dice.name = "Keep Style Random Building Colors";
            SetFixedControlSize(dice, 76, 64);
            DrawDiceIcon(dice.transform);
            Button clear = SGModUIResources._.CreateButton(content, "Clear", controlsX + 92, 120, 150, 64,
                () => SetPickerColors(picker, -1, -1, false));
            clear.name = "Keep Style Clear Building Colors";
            SetFixedControlSize(clear, 150, 64);
            if (picker.showRandom)
            {
                picker.randomButton = SGModUIResources._.CreateButton(content, "Random Style", controlsX + 258, 120, 220, 64,
                    () => picker.randomGroup?.Invoke());
                picker.randomButton.name = "Keep Style Random Style";
                SetFixedControlSize(picker.randomButton, 220, 64);
            }
            PaintStylePickerPalette(picker);
        }

        private RectTransform CreatePaletteColorSlider(StylePicker picker, RectTransform parent, bool primary, float width, float y)
        {
            GameObject trackObject = new GameObject(primary ? "Keep Style Primary Color Slider" : "Keep Style Secondary Color Slider",
                typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(EventTrigger));
            trackObject.transform.SetParent(parent, false);
            RectTransform track = trackObject.GetComponent<RectTransform>();
            track.anchorMin = track.anchorMax = new Vector2(0, 1);
            track.pivot = new Vector2(0, 1);
            track.sizeDelta = new Vector2(width, 24);
            track.anchoredPosition = new Vector2(0, -(y - 12));
            Image hitArea = trackObject.GetComponent<Image>();
            hitArea.color = Color.clear;
            hitArea.raycastTarget = true;
            AddPaletteSliderEvents(trackObject, picker, primary);

            GameObject handleObject = new GameObject("Golden Color Arrow", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            handleObject.transform.SetParent(track, false);
            RectTransform handle = handleObject.GetComponent<RectTransform>();
            handle.anchorMin = new Vector2(0, .5f);
            handle.anchorMax = new Vector2(0, .5f);
            handle.pivot = new Vector2(.5f, .5f);
            handle.sizeDelta = new Vector2(72, 72);
            Image arrow = handleObject.GetComponent<Image>();
            arrow.sprite = GetGroupArrow(false);
            arrow.color = new Color(1f, .72f, .28f, 1f);
            arrow.preserveAspect = true;
            arrow.raycastTarget = true;
            if (!primary) handle.localEulerAngles = new Vector3(0, 0, 180);
            AddPaletteSliderEvents(handleObject, picker, primary);
            if (primary) picker.primaryHandle = handle;
            else picker.secondaryHandle = handle;
            return track;
        }

        private void AddPaletteSliderEvents(GameObject target, StylePicker picker, bool primary)
        {
            EventTrigger trigger = target.GetComponent<EventTrigger>();
            if (trigger == null) trigger = target.AddComponent<EventTrigger>();
            trigger.triggers = new List<EventTrigger.Entry>();
            EventTrigger.Entry down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
            down.callback.AddListener(data => MovePaletteColorSlider(picker, primary, data as PointerEventData));
            trigger.triggers.Add(down);
            EventTrigger.Entry drag = new EventTrigger.Entry { eventID = EventTriggerType.Drag };
            drag.callback.AddListener(data => MovePaletteColorSlider(picker, primary, data as PointerEventData));
            trigger.triggers.Add(drag);
        }

        private void MovePaletteColorSlider(StylePicker picker, bool primary, PointerEventData eventData)
        {
            RectTransform track = picker == null ? null : (primary ? picker.primaryTrack : picker.secondaryTrack);
            if (picker == null || eventData == null || track == null || ColorManager._?.wallColorSets == null ||
                picker.paletteIndex < 0 || picker.paletteIndex >= ColorManager._.wallColorSets.Length) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(track, eventData.position, eventData.pressEventCamera, out Vector2 local)) return;
            ColorSet palette = ColorManager._.wallColorSets[picker.paletteIndex];
            if (palette?.colorSet == null || palette.colorSet.Length == 0) return;
            float pointerX = local.x - track.rect.xMin;
            float defaultX = 28 + palette.colorSet.Length * 43f + 30;
            int nearest = -1;
            float distance = Mathf.Abs(pointerX - defaultX);
            for (int i = 0; i < palette.colorSet.Length; i++)
            {
                float x = 28 + i * 43f + 19;
                float candidateDistance = Mathf.Abs(pointerX - x);
                if (candidateDistance < distance)
                {
                    distance = candidateDistance;
                    nearest = i;
                }
            }
            if (primary) picker.primaryColor = nearest;
            else picker.secondaryColor = nearest;
            UpdatePaletteColorSliders(picker);
            picker.colorsChanged?.Invoke(picker.primaryColor, picker.secondaryColor, true);
        }

        private static void UpdatePaletteColorSliders(StylePicker picker)
        {
            if (picker?.paletteCaption == null || ColorManager._?.wallColorSets == null ||
                picker.paletteIndex < 0 || picker.paletteIndex >= ColorManager._.wallColorSets.Length) return;
            ColorSet palette = ColorManager._.wallColorSets[picker.paletteIndex];
            if (palette?.colorSet == null) return;
            float defaultX = 28 + palette.colorSet.Length * 43f + 30;
            UpdatePaletteSlider(picker.primaryTrack, picker.primaryHandle, picker.primaryColor, palette.colorSet.Length, defaultX);
            UpdatePaletteSlider(picker.secondaryTrack, picker.secondaryHandle, picker.secondaryColor, palette.colorSet.Length, defaultX);
        }

        private static void UpdatePaletteSlider(RectTransform track, RectTransform handle, int selected, int count, float defaultX)
        {
            if (track == null || handle == null) return;
            Vector2 trackSize = track.sizeDelta;
            trackSize.x = Mathf.Max(trackSize.x, defaultX + 40);
            trackSize.y = 24;
            track.sizeDelta = trackSize;
            float x = selected < 0 || selected >= count ? defaultX : 28 + selected * 43f + 19;
            handle.anchoredPosition = new Vector2(x, 0);
        }

        private static void SetFixedControlSize(Button button, float width, float height)
        {
            if (button == null) return;
            RectTransform rect = button.transform as RectTransform;
            if (rect != null)
            {
                Vector2 size = rect.sizeDelta;
                size.x = width;
                size.y = height;
                rect.sizeDelta = size;
            }
            LayoutElement layout = button.GetComponent<LayoutElement>();
            if (layout == null) layout = button.gameObject.AddComponent<LayoutElement>();
            layout.minHeight = layout.preferredHeight = height;
            layout.minWidth = layout.preferredWidth = width;
        }

        private void SetPickerColors(StylePicker picker, int primary, int secondary, bool applyBuilding)
        {
            if (picker == null) return;
            picker.primaryColor = primary;
            picker.secondaryColor = secondary;
            UpdatePaletteColorSliders(picker);
            picker.colorsChanged?.Invoke(primary, secondary, applyBuilding);
        }

        private static void DrawDiceIcon(Transform parent)
        {
            GameObject die = new GameObject("Multicolor Dice", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            die.transform.SetParent(parent, false);
            RectTransform rect = die.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(.5f, .5f);
            rect.anchorMax = new Vector2(.5f, .5f);
            rect.sizeDelta = new Vector2(42, 42);
            Image background = die.GetComponent<Image>();
            background.sprite = GetPaletteDiceSprite();
            background.color = Color.white;
            background.raycastTarget = false;
        }

        private static Sprite paletteDiceSprite;

        private static Sprite GetPaletteDiceSprite()
        {
            if (paletteDiceSprite != null) return paletteDiceSprite;
            const int size = 64;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            Color clear = Color.clear;
            Color outline = new Color(.08f, .12f, .14f, 1f);
            Color top = new Color(1f, .72f, .28f, 1f);
            Color left = new Color(.2f, .72f, .62f, 1f);
            Color right = new Color(.28f, .52f, .8f, 1f);
            Vector2[] topFace = { new Vector2(32, 58), new Vector2(59, 43), new Vector2(32, 28), new Vector2(5, 43) };
            Vector2[] leftFace = { new Vector2(5, 43), new Vector2(32, 28), new Vector2(32, 5), new Vector2(5, 20) };
            Vector2[] rightFace = { new Vector2(32, 28), new Vector2(59, 43), new Vector2(59, 20), new Vector2(32, 5) };
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                Vector2 point = new Vector2(x + .5f, y + .5f);
                Color color = InPolygon(point, topFace) ? top : InPolygon(point, leftFace) ? left : InPolygon(point, rightFace) ? right : clear;
                if (color.a > 0 && (x < 7 || x > 56 || y < 7 || y > 56 || x == 31 || x == 32)) color = outline;
                texture.SetPixel(x, y, color);
            }
            texture.Apply();
            paletteDiceSprite = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(.5f, .5f), 100f);
            paletteDiceSprite.hideFlags = HideFlags.HideAndDontSave;
            return paletteDiceSprite;
        }

        private static bool InPolygon(Vector2 point, Vector2[] vertices)
        {
            bool inside = false;
            for (int i = 0, j = vertices.Length - 1; i < vertices.Length; j = i++)
            {
                Vector2 a = vertices[i];
                Vector2 b = vertices[j];
                if ((a.y > point.y) != (b.y > point.y) &&
                    point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        private static Transform CreatePalettePanel(Transform parent, string name)
        {
            GameObject panelObject = new GameObject(name, typeof(RectTransform), typeof(LayoutElement));
            panelObject.transform.SetParent(parent, false);
            RectTransform panelRect = panelObject.GetComponent<RectTransform>();
            panelRect.anchorMin = Vector2.zero;
            panelRect.anchorMax = Vector2.one;
            panelRect.offsetMin = Vector2.zero;
            panelRect.offsetMax = Vector2.zero;
            panelObject.GetComponent<LayoutElement>().ignoreLayout = true;
            return panelObject.transform;
        }

        private static Sprite paletteSwatchSprite;

        private static Sprite GetPaletteSwatchSprite()
        {
            if (paletteSwatchSprite != null) return paletteSwatchSprite;
            const int resolution = 32;
            Texture2D texture = new Texture2D(resolution, resolution, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            for (int y = 0; y < resolution; y++)
            for (int x = 0; x < resolution; x++)
            {
                float dx = x + .5f - resolution * .5f;
                float dy = y + .5f - resolution * .5f;
                float distance = Mathf.Sqrt(dx * dx + dy * dy);
                texture.SetPixel(x, y, distance <= 14 ? Color.white : Color.clear);
            }
            texture.Apply();
            paletteSwatchSprite = Sprite.Create(texture, new Rect(0, 0, resolution, resolution), new Vector2(.5f, .5f), 100f);
            paletteSwatchSprite.hideFlags = HideFlags.HideAndDontSave;
            return paletteSwatchSprite;
        }

        private static void PaintStylePickerPalette(StylePicker picker)
        {
            if (picker?.paletteCaption == null || ColorManager._?.wallColorSets == null ||
                picker.paletteIndex < 0 || picker.paletteIndex >= ColorManager._.wallColorSets.Length) return;
            ComposePalettePanel(picker.paletteCaption, picker.paletteIndex, picker.paletteDropdown.captionText);
            picker.primaryTrack?.SetAsLastSibling();
            picker.secondaryTrack?.SetAsLastSibling();
        }

        private static void ComposePalettePanel(Transform panel, int paletteIndex, TMP_Text label)
        {
            if (panel == null || label == null || ColorManager._?.wallColorSets == null ||
                paletteIndex < 0 || paletteIndex >= ColorManager._.wallColorSets.Length) return;
            ColorSet palette = ColorManager._.wallColorSets[paletteIndex];
            if (palette?.colorSet == null) return;

            Transform swatches = panel.Find("Swatches");
            if (swatches == null)
            {
                GameObject rowObject = new GameObject("Swatches", typeof(RectTransform));
                rowObject.transform.SetParent(panel, false);
                swatches = rowObject.transform;
            }
            RectTransform rowRect = swatches as RectTransform;
            rowRect.anchorMin = new Vector2(0, .5f);
            rowRect.anchorMax = new Vector2(0, .5f);
            rowRect.pivot = new Vector2(0, .5f);
            const float dotSize = 38;
            const float spacing = 5;
            rowRect.anchoredPosition = new Vector2(28, 0);
            rowRect.sizeDelta = new Vector2(palette.colorSet.Length * dotSize + Mathf.Max(0, palette.colorSet.Length - 1) * spacing, dotSize);

            while (swatches.childCount < palette.colorSet.Length)
            {
                GameObject dotObject = new GameObject("Palette Swatch", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                dotObject.transform.SetParent(swatches, false);
            }
            for (int i = 0; i < swatches.childCount; i++)
            {
                Transform dot = swatches.GetChild(i);
                bool shown = i < palette.colorSet.Length;
                if (dot.gameObject.activeSelf != shown) dot.gameObject.SetActive(shown);
                if (!shown) continue;
                RectTransform dotRect = dot as RectTransform;
                dotRect.anchorMin = new Vector2(0, .5f);
                dotRect.anchorMax = new Vector2(0, .5f);
                dotRect.pivot = new Vector2(0, .5f);
                dotRect.anchoredPosition = new Vector2(i * (dotSize + spacing), 0);
                dotRect.sizeDelta = new Vector2(dotSize, dotSize);
                Image image = dot.GetComponent<Image>();
                image.sprite = GetPaletteSwatchSprite();
                image.preserveAspect = true;
                image.raycastTarget = false;
                image.color = palette.colorSet[i];
            }

            label.transform.SetParent(panel, false);
            RectTransform labelRect = label.rectTransform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(rowRect.anchoredPosition.x + rowRect.sizeDelta.x + 20, 4);
            labelRect.offsetMax = new Vector2(-24, -4);
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
        }

        private void PaintStylePickerPalettePopup(TMP_Dropdown dropdown)
        {
            StylePicker picker = stylePicker;
            if (picker == null || dropdown == null || dropdown != picker.paletteDropdown || DropdownPopupField == null)
                return;
            GameObject popup = DropdownPopupField.GetValue(dropdown) as GameObject;
            ScrollRect scroll = popup != null ? popup.GetComponentInChildren<ScrollRect>(true) : null;
            Transform content = scroll != null ? scroll.content : null;
            if (content == null || ColorManager._?.wallColorSets == null) return;

            int paletteIndex = 0;
            for (int childIndex = 0; childIndex < content.childCount && paletteIndex < ColorManager._.wallColorSets.Length; childIndex++)
            {
                Transform item = content.GetChild(childIndex);
                if (!item.gameObject.activeSelf || item.GetComponentInChildren<Toggle>(true) == null) continue;
                int index = paletteIndex++;
                TMP_Text label = item.GetComponentInChildren<TMP_Text>(true);
                RectTransform itemRect = item as RectTransform;
                if (itemRect != null)
                {
                    Vector2 itemSize = itemRect.sizeDelta;
                    itemSize.y = 64;
                    itemRect.sizeDelta = itemSize;
                }
                LayoutElement itemLayout = item.GetComponent<LayoutElement>();
                if (itemLayout == null) itemLayout = item.gameObject.AddComponent<LayoutElement>();
                itemLayout.minHeight = 64;
                itemLayout.preferredHeight = 64;
                Transform panel = item.Find("Keep Style Palette Item Panel");
                if (panel == null) panel = CreatePalettePanel(item, "Keep Style Palette Item Panel");
                ComposePalettePanel(panel, index, label);
            }
        }

        private void PrepareStylePickerPalettePopup(TMP_Dropdown dropdown)
        {
            if (stylePicker == null || dropdown == null || dropdown != stylePicker.paletteDropdown || dropdown.template == null)
                return;
            Canvas canvas = dropdown.GetComponentInParent<Canvas>()?.rootCanvas;
            RectTransform canvasRect = canvas != null ? canvas.transform as RectTransform : null;
            RectTransform dropdownRect = dropdown.transform as RectTransform;
            float availableHeight = canvasRect != null ? canvasRect.rect.height - 96 : Screen.height * .8f;
            if (canvasRect != null && dropdownRect != null)
            {
                Vector3[] corners = new Vector3[4];
                dropdownRect.GetWorldCorners(corners);
                float bottom = float.MaxValue;
                float top = float.MinValue;
                for (int i = 0; i < corners.Length; i++)
                {
                    float y = canvasRect.InverseTransformPoint(corners[i]).y;
                    bottom = Mathf.Min(bottom, y);
                    top = Mathf.Max(top, y);
                }
                float below = bottom - canvasRect.rect.yMin - 32;
                float above = canvasRect.rect.yMax - top - 32;
                availableHeight = Mathf.Max(above, below);
            }
            int optionCount = dropdown.options != null ? dropdown.options.Count : 0;
            float desiredHeight = Mathf.Max(64, optionCount * 64f + 8);
            TMP_Text templateText = dropdown.itemText;
            Transform templateItem = templateText != null ? templateText.transform : null;
            while (templateItem != null && templateItem.GetComponentInChildren<Toggle>(true) == null && templateItem != dropdown.template)
                templateItem = templateItem.parent;
            RectTransform templateItemRect = templateItem as RectTransform;
            if (templateItemRect != null)
            {
                Vector2 itemSize = templateItemRect.sizeDelta;
                itemSize.y = 64;
                templateItemRect.sizeDelta = itemSize;
                LayoutElement itemLayout = templateItem.GetComponent<LayoutElement>();
                if (itemLayout == null) itemLayout = templateItem.gameObject.AddComponent<LayoutElement>();
                itemLayout.minHeight = 64;
                itemLayout.preferredHeight = 64;
            }
            Vector2 templateSize = dropdown.template.sizeDelta;
            templateSize.y = Mathf.Min(desiredHeight, Mathf.Max(64, availableHeight));
            dropdown.template.sizeDelta = templateSize;
        }

        private void SetAllStyleGroups(StylePicker picker, bool collapsed)
        {
            if (picker == null) return;
            foreach (StyleOption option in picker.options)
            {
                if (option.isDefault) continue;
                picker.collapsed[option.group] = collapsed;
                collapsedStyleGroups[option.group] = collapsed;
            }
            SaveKeepStyleJson();
            RebuildStylePicker(picker);
        }

        private void RebuildStylePicker(StylePicker picker, bool scrollSelectedStyle = true)
        {
            if (picker == null || picker.rows == null) return;
            UpdateStylePickerTitle(picker);
            for (int i = picker.rows.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(picker.rows.GetChild(i).gameObject);

            List<string> groupOrder = new List<string>();
            foreach (StyleOption option in picker.options)
            {
                if (option.isDefault) continue;
                if (!GroupHasVisibleStyle(picker, option.group)) continue;
                if (!groupOrder.Contains(option.group)) groupOrder.Add(option.group);
            }

            Dictionary<RectTransform, int> selectedGroupRows = new Dictionary<RectTransform, int>();
            RectTransform selectedStyleRow = null;
            foreach (string group in groupOrder)
            {
                bool collapsed = picker.collapsed.TryGetValue(group, out bool isCollapsed) && isCollapsed;
                RectTransform groupRow = SGModUIResources.AddRow(picker.rows, 64);
                int groupState = GetGroupChoiceState(PickerChoice(picker), picker.options, group);
                UnityEngine.Events.UnityAction toggleGroup = () =>
                {
                    picker.collapsed[group] = !collapsed;
                    collapsedStyleGroups[group] = !collapsed;
                    SaveKeepStyleJson();
                    RebuildStylePicker(picker);
                };
                CreateGroupHeader(groupRow);
                if (collapsed && picker.groupTooltipsEnabled)
                    RegisterStylePickerTooltip(groupRow.gameObject.AddComponent<ToolTipTrigger>(), picker,
                        () => GetVisibleGroupStyles(picker, group), () => true, group);
                CreateDisclosureButton(groupRow, collapsed, toggleGroup);
                string groupCaption = group + GroupAvailabilitySuffix(picker.options, group, picker.previewEstates);
                TextMeshProUGUI groupLabel = SGModUIResources._.CreateLabel(groupRow, groupCaption, 0, 0, 0, 64, 36);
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


                Button allGroup = SGModUIResources._.CreateButton(groupRow, "All", 0, 4, picker.multiSelect ? 128 : 260, 56, () =>
                {
                    if (picker.multiSelect)
                    {
                        List<StyleOption> allGroupStyles = picker.options.FindAll(option => !option.isDefault && option.group == group);
                        picker.draftChoice = SetVisibleGroupChoice(picker.draftChoice, group, allGroupStyles,
                            GetVisibleGroupStyles(picker, group), selected: true);
                        RebuildStylePicker(picker);
                    }
                    else
                    {
                        picker.select?.Invoke(new StyleOption { group = group, entireGroup = true });
                        CloseStylePicker();
                    }
                });
                LayoutElement allLayout = allGroup.gameObject.AddComponent<LayoutElement>();
                allLayout.minWidth = picker.multiSelect ? 128 : 260;
                allLayout.preferredWidth = picker.multiSelect ? 128 : 260;
                allLayout.minHeight = 56;
                allLayout.preferredHeight = 56;
                allGroup.transition = Selectable.Transition.None;
                allGroup.transition = Selectable.Transition.None;
                if (picker.multiSelect)
                {
                    Button noneGroup = SGModUIResources._.CreateButton(groupRow, "None", 0, 4, 128, 56, () =>
                    {
                        List<StyleOption> allGroupStyles = picker.options.FindAll(option => !option.isDefault && option.group == group);
                        picker.draftChoice = SetVisibleGroupChoice(picker.draftChoice, group, allGroupStyles,
                            GetVisibleGroupStyles(picker, group), selected: false);
                        RebuildStylePicker(picker);
                    });
                    LayoutElement noneLayout = noneGroup.gameObject.AddComponent<LayoutElement>();
                    noneLayout.minWidth = 128;
                    noneLayout.preferredWidth = 128;
                    noneLayout.minHeight = 56;
                    noneLayout.preferredHeight = 56;
                    noneGroup.transition = Selectable.Transition.None;
                }
                if (groupState > 0) selectedGroupRows[groupRow] = groupState;


                if (collapsed) continue;
                List<StyleOption> groupStyles = GetVisibleGroupStyles(picker, group);
                const float tileSize = 364f;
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
                        StyleOption selectedVariant = GetStyleVariant(selected, picker.selectionEstate, picker.selectionHeight);
                        StyleOption previewVariant = GetPreferredPreviewVariant(selected, picker);
                        float x = 8f + (item - start) * (tileSize + tileGap);
                        Button styleButton = SGModUIResources._.CreateButton(iconRow, "", x, 4, tileSize, tileSize, () =>
                        {
                            if (picker.multiSelect)
                            {
                                picker.draftChoice = ToggleStyleChoice(picker.draftChoice, selected, picker.options);
                                RebuildStylePicker(picker);
                            }
                            else
                            {
                                picker.select?.Invoke(selected);
                                CloseStylePicker();
                            }
                        }, 18f);
                        styleButton.interactable = picker.multiSelect || selectedVariant != null;
                        styleButton.name = "Keep Style Preview " + selected.label;
                        if (GroupIdenticalIncomeModels(selected).Count > 1)
                        {
                            RegisterStylePickerTooltip(styleButton.gameObject.AddComponent<ToolTipTrigger>(), picker,
                                () => new List<StyleOption> { selected }, () => false, selected.label);
                        }
                        Image buttonGraphic = styleButton.GetComponent<Image>();
                        if (buttonGraphic != null)
                        {
                            buttonGraphic.color = new Color(1f, 1f, 1f, 0f);
                            styleButton.targetGraphic = null;
                        }
                        TMP_Text styleText = styleButton.GetComponentInChildren<TMP_Text>(true);
                        if (styleText != null) styleText.text = string.Empty;
                        bool isSelected = IsSelectedStyle(PickerChoice(picker), selected);
                        if (isSelected && !string.IsNullOrEmpty(selected.id)) selectedStyleRow = iconRow;

                        if (previewVariant != null)
                        {
                            float previewX = x + (tileSize - previewSize) * .5f;
                            Image maskImage = SGModUIResources._.CreateImage(iconRow, GetRoundedPreviewMask(), previewX, 8f, previewSize, previewSize);
                            maskImage.name = "Keep Style Rounded Preview Mask " + selected.label;
                            maskImage.raycastTarget = false;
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
                            RequestStylePreview(previewVariant, sprite =>
                            {
                                if (preview == null || sprite == null) return;
                                preview.sprite = sprite;
                                preview.color = Color.white;
                                preview.preserveAspect = true;
                            });
                            if (isSelected) AddPickerOutline(iconRow, previewX - 8f, 0f, previewSize + 16f, previewSize + 16f,
                                groupState == 2 ? new Color(1f, .72f, .28f, 1f) : new Color(.72f, .78f, .82f, 1f));
                        }
                        GameObject captionObject = UnityEngine.Object.Instantiate(ToolTip._.text.gameObject, iconRow, false);
                        captionObject.name = "Keep Style Preview Caption " + selected.label;
                        TMP_Text caption = captionObject.GetComponent<TMP_Text>();
                        caption.enabled = true;
                        caption.text = FormatStylePickerCaption(selected, picker.previewEstates);
                        caption.color = ColorManager._.lightWhiteSG;
                        caption.fontStyle &= ~(FontStyles.UpperCase | FontStyles.SmallCaps);
                        caption.fontSize = 24;
                        caption.enableAutoSizing = false;
                        caption.enableWordWrapping = true;
                        caption.overflowMode = TextOverflowModes.Overflow;
                        caption.alignment = TextAlignmentOptions.Center;
                        caption.raycastTarget = false;
                        SGModUIResources.Place(caption, x + 8f, 268f, tileSize - 16f, 92f);
                        LayoutElement captionLayout = caption.GetComponent<LayoutElement>();
                        if (captionLayout != null) captionLayout.ignoreLayout = true;
                    }
                }
            }
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(picker.rows);
            foreach (KeyValuePair<RectTransform, int> entry in selectedGroupRows)
                AddPanelOutline(entry.Key, entry.Value == 2 ? new Color(1f, .72f, .28f, .98f) : new Color(.72f, .78f, .82f, .98f));
            UpdateMultiSelectControls(picker);
            if (scrollSelectedStyle && selectedStyleRow != null) ScrollStylePreviewIntoView(picker, selectedStyleRow);
        }

        private static void ScrollStylePreviewIntoView(StylePicker picker, RectTransform row)
        {
            if (picker?.scroll == null || picker.scroll.content == null || row == null) return;
            Canvas.ForceUpdateCanvases();
            RectTransform content = picker.scroll.content;
            RectTransform viewport = picker.scroll.viewport;
            float maxOffset = Mathf.Max(0, content.rect.height - viewport.rect.height);
            if (maxOffset <= 0) return;
            Bounds bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(content, row);
            float offset = Mathf.Clamp(-bounds.max.y - 16, 0, maxOffset);
            picker.scroll.verticalNormalizedPosition = 1f - offset / maxOffset;
            picker.scroll.StopMovement();
        }

        private static bool IsSelectedStyle(StyleChoice choice, StyleOption option)
        {
            if (option == null) return false;
            if (option.isDefault) return ChoiceSelections(choice).Count == 0;
            return ChoiceHasStyle(choice, option.group, option.label);
        }

        private static int GetGroupChoiceState(StyleChoice choice, List<StyleOption> options, string group)
        {
            if (ChoiceHasGroup(choice, group)) return 2;
            List<StyleOption> members = options.FindAll(option => !option.isDefault && option.group == group);
            if (members.Count == 0) return 0;
            int count = 0;
            foreach (StyleOption option in members)
                if (ChoiceHasStyle(choice, group, option.label)) count++;
            return count == 0 ? 0 : count == members.Count ? 2 : 1;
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

        private static void AddPickerOutline(RectTransform parent, float x, float y, float width, float height, Color? tint = null)
        {
            Image outline = SGModUIResources._.CreateImage(parent, GetSelectedPreviewOutline(), x, y, width, height);
            outline.name = "Keep Style Selected Dashed Gold Outline";
            outline.raycastTarget = false;
            outline.preserveAspect = false;
            if (tint.HasValue) outline.color = tint.Value;
        }

        private static void AddPanelOutline(RectTransform panel, Color color)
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
            Color gold = color;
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
            string key = SGModBuilding.FamilyKey(family) + "|" + option.id + "|" + version + "|palette:0|" + PreviewCacheVersion;
            if (stylePreviewCache.TryGetValue(key, out Sprite cached) && cached != null)
            {
                ready(cached);
                return;
            }

            string folder = Path.Combine(SettingsFolder, "style-previews");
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
                    if (!new SGModBuildingCategory().Preview(item, Mod, out preview, out _))
                        preview = null;
                }
                catch (Exception)
                {
                    preview = null;
                }

                if (preview != null)
                {
                    Material coloredMaterial = null;
                    Material coloredGlass = null;
                    Texture2D tintedAlbedo = null;
                    Mesh groundedMesh = null;
                    try
                    {
                        Mesh captureMesh = preview.mesh;
                        float groundY = GetStylePreviewGroundY(request);
                        groundedMesh = CreateGroundClippedPreviewMesh(preview.mesh, groundY);
                        if (groundedMesh != null)
                        {
                            preview.owned.Add(groundedMesh);
                            captureMesh = groundedMesh;
                        }
                        Material buildingMaterial = request.family?.lod0Sets != null && request.index >= 0 && request.index < request.family.lod0Sets.Length
                            ? request.family.lod0Sets[request.index]?.material : null;
                        Material previewSourceMaterial = preview.material != null ? preview.material : buildingMaterial;
                        if (preview.mesh != null && previewSourceMaterial != null)
                        {
                            coloredMaterial = new Material(previewSourceMaterial);
                            if (ColorManager._?.wallColorSets != null && ColorManager._.wallColorSets.Length > 0)
                            {
                                ColorSet firstPalette = ColorManager._.wallColorSets[0];
                                if (firstPalette?.colorSet != null && firstPalette.colorSet.Length > 0)
                                {
                                    (Color primary, Color secondary) = ChooseRandomPreviewColors(firstPalette);
                                    Color roof = ChooseRandomPreviewRoofColor(firstPalette);
                                    primary = ColorManager.EstatatizeWallColor(primary, request.family.estate, false);
                                    secondary = ColorManager.EstatatizeWallColor(secondary, request.family.estate, false);
                                    tintedAlbedo = BuildTintedPreviewAlbedo(buildingMaterial, primary, secondary, roof);
                                    if (tintedAlbedo != null && coloredMaterial.HasProperty("_AlbedoMap"))
                                        coloredMaterial.SetTexture("_AlbedoMap", tintedAlbedo);
                                    ApplyFacadePreviewColors(coloredMaterial, primary, secondary, roof);
                                    PreviewDaylightRenderPatch.SetBuildingColors(primary, secondary, roof);
                                }
                            }
                            if (preview.glass != null) coloredGlass = new Material(preview.glass);

                            UIPreviewGenerator generator = UIPreviewGenerator._;
                            if (generator != null)
                            {
                                List<GameObject> previewProps = null;
                                try
                                {
                                    previewProps = CreateStylePreviewProps(request, generator);
                                    yield return generator.CapturePreviewCoroutine(captureMesh, coloredMaterial, 256, 3f, captured => sprite = captured,
                                        preview.rotationY, 0f, null, coloredGlass, 0f);
                                }
                                finally
                                {
                                    DestroyPreviewProps(previewProps);
                                    PreviewDaylightRenderPatch.ClearBuildingColors();
                                }
                            }
                            else PreviewDaylightRenderPatch.ClearBuildingColors();
                        }
                    }
                    finally
                    {
                        PreviewDaylightRenderPatch.ClearBuildingColors();
                        if (coloredMaterial != null) UnityEngine.Object.Destroy(coloredMaterial);
                        if (coloredGlass != null) UnityEngine.Object.Destroy(coloredGlass);
                        if (tintedAlbedo != null) UnityEngine.Object.Destroy(tintedAlbedo);
                        preview.Dispose();
                    }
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

        private struct PreviewVertex
        {
            public Vector3 position;
            public Vector3 normal;
            public Vector2 uv;
            public Vector2 uv2;
            public Color color;
            public Vector4 tangent;

            public static PreviewVertex Lerp(PreviewVertex a, PreviewVertex b, float t, float groundY)
            {
                PreviewVertex result = new PreviewVertex
                {
                    position = Vector3.LerpUnclamped(a.position, b.position, t),
                    normal = Vector3.LerpUnclamped(a.normal, b.normal, t),
                    uv = Vector2.LerpUnclamped(a.uv, b.uv, t),
                    uv2 = Vector2.LerpUnclamped(a.uv2, b.uv2, t),
                    color = Color.LerpUnclamped(a.color, b.color, t),
                    tangent = Vector4.LerpUnclamped(a.tangent, b.tangent, t)
                };
                result.position.y = groundY;
                if (result.normal.sqrMagnitude > 0.0001f) result.normal.Normalize();
                Vector3 tangentDirection = new Vector3(result.tangent.x, result.tangent.y, result.tangent.z);
                if (tangentDirection.sqrMagnitude > 0.0001f)
                {
                    tangentDirection.Normalize();
                    result.tangent.x = tangentDirection.x;
                    result.tangent.y = tangentDirection.y;
                    result.tangent.z = tangentDirection.z;
                }
                return result;
            }
        }

        private static Mesh CreateGroundClippedPreviewMesh(Mesh source, float groundY)
        {
            if (source == null || source.vertexCount == 0 || source.bounds.min.y >= groundY) return null;
            Vector3[] positions = source.vertices;
            Vector3[] normals = source.normals;
            Vector2[] uv = source.uv;
            Vector2[] uv2 = source.uv2;
            Color[] colors = source.colors;
            Vector4[] tangents = source.tangents;
            List<Vector3> outPositions = new List<Vector3>();
            List<Vector3> outNormals = new List<Vector3>();
            List<Vector2> outUv = new List<Vector2>();
            List<Vector2> outUv2 = new List<Vector2>();
            List<Color> outColors = new List<Color>();
            List<Vector4> outTangents = new List<Vector4>();
            List<int[]> submeshTriangles = new List<int[]>();

            PreviewVertex ReadVertex(int index)
            {
                return new PreviewVertex
                {
                    position = positions[index],
                    normal = normals.Length == positions.Length ? normals[index] : Vector3.up,
                    uv = uv.Length == positions.Length ? uv[index] : Vector2.zero,
                    uv2 = uv2.Length == positions.Length ? uv2[index] : Vector2.zero,
                    color = colors.Length == positions.Length ? colors[index] : Color.white,
                    tangent = tangents.Length == positions.Length ? tangents[index] : new Vector4(1, 0, 0, 1)
                };
            }

            int AppendVertex(PreviewVertex vertex)
            {
                int index = outPositions.Count;
                outPositions.Add(vertex.position);
                outNormals.Add(vertex.normal);
                outUv.Add(vertex.uv);
                outUv2.Add(vertex.uv2);
                outColors.Add(vertex.color);
                outTangents.Add(vertex.tangent);
                return index;
            }

            for (int submesh = 0; submesh < source.subMeshCount; submesh++)
            {
                if (source.GetTopology(submesh) != MeshTopology.Triangles)
                {
                    submeshTriangles.Add(Array.Empty<int>());
                    continue;
                }
                int[] sourceIndices = source.GetIndices(submesh);
                List<int> indices = new List<int>();
                for (int triangle = 0; triangle + 2 < sourceIndices.Length; triangle += 3)
                {
                    List<PreviewVertex> polygon = new List<PreviewVertex>
                    {
                        ReadVertex(sourceIndices[triangle]),
                        ReadVertex(sourceIndices[triangle + 1]),
                        ReadVertex(sourceIndices[triangle + 2])
                    };
                    List<PreviewVertex> clipped = new List<PreviewVertex>(4);
                    PreviewVertex previous = polygon[polygon.Count - 1];
                    bool previousInside = previous.position.y >= groundY;
                    foreach (PreviewVertex current in polygon)
                    {
                        bool currentInside = current.position.y >= groundY;
                        if (currentInside != previousInside)
                        {
                            float denominator = current.position.y - previous.position.y;
                            float t = Mathf.Abs(denominator) < 0.000001f ? 0f : (groundY - previous.position.y) / denominator;
                            clipped.Add(PreviewVertex.Lerp(previous, current, t, groundY));
                        }
                        if (currentInside) clipped.Add(current);
                        previous = current;
                        previousInside = currentInside;
                    }
                    if (clipped.Count < 3) continue;
                    int first = AppendVertex(clipped[0]);
                    for (int i = 1; i + 1 < clipped.Count; i++)
                    {
                        indices.Add(first);
                        indices.Add(AppendVertex(clipped[i]));
                        indices.Add(AppendVertex(clipped[i + 1]));
                    }
                }
                submeshTriangles.Add(indices.ToArray());
            }

            if (outPositions.Count == 0) return new Mesh { name = source.name + " ground-clipped" };
            Mesh result = new Mesh
            {
                name = source.name + " ground-clipped",
                indexFormat = outPositions.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16
            };
            result.SetVertices(outPositions);
            if (normals.Length == positions.Length) result.SetNormals(outNormals);
            if (uv.Length == positions.Length) result.SetUVs(0, outUv);
            if (uv2.Length == positions.Length) result.SetUVs(1, outUv2);
            if (colors.Length == positions.Length) result.SetColors(outColors);
            if (tangents.Length == positions.Length) result.SetTangents(outTangents);
            result.subMeshCount = source.subMeshCount;
            for (int submesh = 0; submesh < submeshTriangles.Count; submesh++)
                result.SetTriangles(submeshTriangles[submesh], submesh, false);
            if (normals.Length != positions.Length) result.RecalculateNormals();
            result.RecalculateBounds();
            return result;
        }

        private static List<GameObject> CreateStylePreviewProps(StylePreviewRequest request, UIPreviewGenerator generator)
        {
            List<GameObject> created = new List<GameObject>();
            try
            {
                LotUnit lot = PreviewScratchLotField?.GetValue(null) as LotUnit;
                if (lot == null || request?.family == null || request.index < 0 || request.index >= request.family.lod0Sets.Length ||
                    LotManager.building == null || VPIGBuildingManager.Catalog() == null || PropsLibrary._ == null)
                    return created;

                GameObject stage = PreviewStageObjectField?.GetValue(generator) as GameObject;
                if (stage == null) return created;

                lot.data.set[0] = (byte)request.index;
                lot.data.buildingSetID = SGModBuilding.GetID(request.family, request.index);
                LotBuilding building = LotManager.building;
                BlockData[] blocks = building.BlockDataOf(lot);
                lot.data.blockData = blocks;
                Vector3 normalizationOffset = GetStylePreviewNormalizationOffset(lot, building, request.family.lod0Sets[request.index], blocks);
                lot.pus.Clear();
                new LotProping().GatherPropsOnBuildingBlocks(lot);

                foreach (PropUnit propUnit in lot.pus)
                {
                    if (propUnit == null || propUnit.propType == PropType.BrandSign || propUnit.propType == PropType.Smoke ||
                        propUnit.propType == PropType.Flora)
                        continue;

                    Unity.Mathematics.int2 seed = new Unity.Mathematics.int2(
                        (int)(propUnit.position.x * 10f) + 7919 * (int)(propUnit.position.y * 10f),
                        (int)(propUnit.position.z * 10f) + 7919 * lot.data.lotIndex);
                    if (Utils.GetDeterministic01(seed) > PropsLibrary.GetPropDensity(lot.estate, propUnit.propType, propUnit.space, lot.isHouse))
                        continue;

                    int propSize;
                    GameObject prefab = PropsLibrary._.GetRandom(lot, propUnit.propType, seed, out propSize, propUnit.space);
                    if (prefab == null) continue;

                    float extraRotation = propUnit.propType == PropType.Roof ? Utils.GetRandomRotation(seed) : 0f;
                    GameObject root = new GameObject("Keep Style Preview " + propUnit.propType);
                    created.Add(root);
                    root.transform.SetParent(stage.transform, true);
                    root.transform.SetPositionAndRotation(
                        generator.spawnPoint + normalizationOffset + propUnit.position,
                        Quaternion.Euler(0f, propUnit.rotationY + extraRotation, 0f));
                    root.transform.localScale = Vector3.one;
                    CopyPreviewPropRenderers(prefab.transform, root.transform, stage.layer);
                }
            }
            catch (Exception)
            {
                DestroyPreviewProps(created);
                created.Clear();
            }

            return created;
        }

        private static Vector3 GetStylePreviewNormalizationOffset(LotUnit lot, LotBuilding building, Set set, BlockData[] blocks)
        {
            List<CombineInstance> parts = new List<CombineInstance>();
            float blockHeight = Assets.GetBlockHeight(lot.estate, lot.data.floorsReal, lot.rci);
            foreach (BlockData block in blocks)
            {
                if (block.shape == 5 || (block.shape == 4 && block.roof == 0)) continue;
                GameObject prefab = set.GetSubSetOrNull(building.GetSubSet(lot, block.floorBLOCK, block), block.shape);
                MeshFilter filter = prefab == null ? null : prefab.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null) continue;
                parts.Add(new CombineInstance
                {
                    mesh = filter.sharedMesh,
                    transform = Matrix4x4.TRS(
                        building.TileToBlockPosition(lot, block, blockHeight),
                        Quaternion.Euler(0f, DataConverter.ByteToRotation(block.rotationY), 0f),
                        Vector3.one)
                });
            }

            if (parts.Count == 0) return Vector3.zero;
            Mesh combined = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            try
            {
                combined.CombineMeshes(parts.ToArray(), mergeSubMeshes: true, useMatrices: true);
                Bounds bounds = combined.bounds;
                return new Vector3(-bounds.center.x, -bounds.min.y, -bounds.center.z);
            }
            finally
            {
                UnityEngine.Object.Destroy(combined);
            }
        }

        private static float GetStylePreviewGroundY(StylePreviewRequest request)
        {
            try
            {
                LotUnit lot = PreviewScratchLotField?.GetValue(null) as LotUnit;
                if (lot == null || request?.family?.lod0Sets == null || request.index < 0 ||
                    request.index >= request.family.lod0Sets.Length || LotManager.building == null) return 0f;
                lot.data.set[0] = (byte)request.index;
                lot.data.buildingSetID = SGModBuilding.GetID(request.family, request.index);
                LotBuilding building = LotManager.building;
                BlockData[] blocks = building.BlockDataOf(lot);
                return GetStylePreviewNormalizationOffset(lot, building, request.family.lod0Sets[request.index], blocks).y;
            }
            catch (Exception)
            {
                return 0f;
            }
        }

        private static void CopyPreviewPropRenderers(Transform source, Transform parent, int layer)
        {
            HashSet<Renderer> lodRenderers = new HashSet<Renderer>();
            HashSet<Renderer> nearRenderers = new HashSet<Renderer>();
            foreach (LODGroup group in source.GetComponentsInChildren<LODGroup>(true))
            {
                LOD[] lods = group.GetLODs();
                for (int i = 0; i < lods.Length; i++)
                    foreach (Renderer renderer in lods[i].renderers)
                        if (renderer != null) lodRenderers.Add(renderer);
                if (lods.Length > 0)
                    foreach (Renderer renderer in lods[0].renderers)
                        if (renderer != null) nearRenderers.Add(renderer);
            }
            CopyPreviewPropRenderers(source, parent, layer, lodRenderers, nearRenderers);
        }

        private static void CopyPreviewPropRenderers(Transform source, Transform parent, int layer,
            HashSet<Renderer> lodRenderers, HashSet<Renderer> nearRenderers)
        {
            GameObject copy = new GameObject(source.name);
            copy.layer = layer;
            copy.transform.SetParent(parent, false);
            copy.transform.localPosition = source.localPosition;
            copy.transform.localRotation = source.localRotation;
            copy.transform.localScale = source.localScale;

            MeshFilter sourceFilter = source.GetComponent<MeshFilter>();
            MeshRenderer sourceRenderer = source.GetComponent<MeshRenderer>();
            bool rendererIsPreviewLod = sourceRenderer != null &&
                (lodRenderers.Count == 0 || !lodRenderers.Contains(sourceRenderer) || nearRenderers.Contains(sourceRenderer));
            if (sourceFilter != null && sourceFilter.sharedMesh != null && sourceRenderer != null && rendererIsPreviewLod)
            {
                copy.AddComponent<MeshFilter>().sharedMesh = sourceFilter.sharedMesh;
                MeshRenderer renderer = copy.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = sourceRenderer.sharedMaterials;
                renderer.enabled = true;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = sourceRenderer.receiveShadows;
            }

            for (int i = 0; i < source.childCount; i++)
                CopyPreviewPropRenderers(source.GetChild(i), copy.transform, layer, lodRenderers, nearRenderers);
        }

        private static void DestroyPreviewProps(List<GameObject> previewProps)
        {
            if (previewProps == null) return;
            foreach (GameObject previewProp in previewProps)
                if (previewProp != null) UnityEngine.Object.Destroy(previewProp);
        }

        private static (Color primary, Color secondary) ChooseRandomPreviewColors(ColorSet palette)
        {
            if (palette?.colorSet == null || palette.colorSet.Length == 0) return (Color.white, Color.white);
            List<int> choices = new List<int>();
            for (int i = 0; i < palette.colorSet.Length; i++)
                if (!IsWhitePreviewColor(palette.colorSet[i])) choices.Add(i);
            if (choices.Count == 0)
                for (int i = 0; i < palette.colorSet.Length; i++) choices.Add(i);

            int primary = choices[UnityEngine.Random.Range(0, choices.Count)];
            int secondary = primary;
            List<int> contrastingColors = new List<int>();
            Color primaryColor = palette.colorSet[primary];
            foreach (int i in choices)
            {
                if (i == primary) continue;
                Color candidate = palette.colorSet[i];
                float dr = candidate.r - primaryColor.r;
                float dg = candidate.g - primaryColor.g;
                float db = candidate.b - primaryColor.b;
                if (dr * dr + dg * dg + db * db >= 0.12f) contrastingColors.Add(i);
            }
            if (contrastingColors.Count > 0)
                secondary = contrastingColors[UnityEngine.Random.Range(0, contrastingColors.Count)];
            else if (choices.Count > 1)
            {
                int offset = UnityEngine.Random.Range(0, choices.Count - 1);
                secondary = choices[offset >= choices.IndexOf(primary) ? offset + 1 : offset];
            }

            return (palette.colorSet[primary], palette.colorSet[secondary]);
        }

        private static bool IsWhitePreviewColor(Color color)
        {
            Color.RGBToHSV(color, out _, out float saturation, out float value);
            return value >= .88f && saturation <= .18f;
        }

        private static void ApplyFacadePreviewColors(Material material, Color primary, Color secondary, Color roof)
        {
            if (material == null) return;
            material.SetColor("_BColor", primary);
            material.SetColor("_RColor", secondary);
            if (material.HasProperty("_GColor")) material.SetColor("_GColor", roof);
        }

        private static Color ChooseRandomPreviewRoofColor(ColorSet fallbackPalette)
        {
            ColorSet roofPalette = ColorManager._?.houseRoofColors;
            Color[] roofColors = roofPalette?.colorSet;
            List<int> choices = new List<int>();
            ColorSet sourcePalette = roofColors != null && roofColors.Length > 0 ? roofPalette : null;
            if (sourcePalette?.colorSet != null)
                for (int i = 0; i < sourcePalette.colorSet.Length; i++)
                    if (!IsWhitePreviewColor(sourcePalette.colorSet[i])) choices.Add(i);
            if (choices.Count == 0)
            {
                sourcePalette = fallbackPalette;
                if (sourcePalette?.colorSet != null)
                    for (int i = 0; i < sourcePalette.colorSet.Length; i++)
                        if (!IsWhitePreviewColor(sourcePalette.colorSet[i])) choices.Add(i);
            }
            if (choices.Count == 0) return new Color(.58f, .39f, .29f, 1f);
            return sourcePalette.colorSet[choices[UnityEngine.Random.Range(0, choices.Count)]];
        }

        private static Texture2D BuildTintedPreviewAlbedo(Material buildingMaterial, Color primary, Color secondary, Color roof)
        {
            if (buildingMaterial == null || !buildingMaterial.HasProperty("_BaseColorMap") || !buildingMaterial.HasProperty("_TintMask"))
                return null;
            Texture albedoSource = buildingMaterial.GetTexture("_BaseColorMap");
            Texture maskSource = buildingMaterial.GetTexture("_TintMask");
            if (albedoSource == null || maskSource == null) return null;

            Texture2D albedo = null;
            Texture2D mask = null;
            try
            {
                float scale = Mathf.Min(1f, 512f / Mathf.Max(albedoSource.width, albedoSource.height));
                int width = Mathf.Max(1, Mathf.RoundToInt(albedoSource.width * scale));
                int height = Mathf.Max(1, Mathf.RoundToInt(albedoSource.height * scale));
                albedo = ReadPreviewTexture(albedoSource, width, height);
                mask = ReadPreviewTexture(maskSource, width, height);
                if (albedo == null || mask == null) return null;

                Color[] basePixels = albedo.GetPixels();
                Color[] maskPixels = mask.GetPixels();
                Color[] result = new Color[basePixels.Length];
                for (int y = 0; y < albedo.height; y++)
                for (int x = 0; x < albedo.width; x++)
                {
                    int sourceIndex = y * albedo.width + x;
                    int maskX = Mathf.Min(mask.width - 1, x * mask.width / albedo.width);
                    int maskY = Mathf.Min(mask.height - 1, y * mask.height / albedo.height);
                    Color channels = maskPixels[maskY * mask.width + maskX];
                    Color pixel = basePixels[sourceIndex];
                    pixel = Color.Lerp(pixel, secondary, channels.r);
                    pixel = Color.Lerp(pixel, roof, channels.g);
                    pixel = Color.Lerp(pixel, primary, channels.b);
                    result[sourceIndex] = pixel;
                }

                Texture2D tinted = new Texture2D(albedo.width, albedo.height, TextureFormat.RGBA32, false, false)
                {
                    name = "Keep Style tinted preview albedo",
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = albedo.filterMode,
                    wrapMode = albedo.wrapMode
                };
                tinted.SetPixels(result);
                tinted.Apply(false, false);
                return tinted;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                if (albedo != null) UnityEngine.Object.Destroy(albedo);
                if (mask != null) UnityEngine.Object.Destroy(mask);
            }
        }

        private static Texture2D ReadPreviewTexture(Texture source, int width, int height)
        {
            if (source == null || source.width <= 0 || source.height <= 0 || width <= 0 || height <= 0) return null;
            RenderTexture renderTexture = null;
            RenderTexture previous = RenderTexture.active;
            Texture2D readable = null;
            try
            {
                renderTexture = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
                Graphics.Blit(source, renderTexture);
                RenderTexture.active = renderTexture;
                readable = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                readable.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                readable.Apply(false, false);
                return readable;
            }
            catch (Exception)
            {
                if (readable != null) UnityEngine.Object.Destroy(readable);
                return null;
            }
            finally
            {
                RenderTexture.active = previous;
                if (renderTexture != null) RenderTexture.ReleaseTemporary(renderTexture);
            }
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
            background.raycastTarget = true;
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
            {
                UnregisterStylePickerTooltips(stylePicker);
                CaptureStylePickerPosition(stylePicker.window.transform as RectTransform);
                SGModUIResources.CloseWindow(stylePicker.window);
            }
            stylePicker = null;
        }

        private void UnregisterStylePickerTooltips(StylePicker picker)
        {
            if (picker == null) return;
            foreach (ToolTipTrigger trigger in picker.tooltipTriggers)
            {
                if (trigger == null) continue;
                styleTooltipOptions.Remove(trigger);
                styleTooltipGroupSelection.Remove(trigger);
                styleTooltipAllVariants.Remove(trigger);
                styleTooltipPalettes.Remove(trigger);
            }
            picker.tooltipTriggers.Clear();
        }

        private static void SetButtonText(Button button, string text)
        {
            if (button == null) return;
            TMP_Text caption = button.GetComponentInChildren<TMP_Text>(true);
            if (caption != null)
            {
                caption.fontStyle &= ~(FontStyles.UpperCase | FontStyles.SmallCaps);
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
                SaveKeepStyleJson();
                return;
            }

            if (TryGetCurrentStyleId(lot, out string styleId)) keepStyles[lot.data.lotIndex] = ChoiceForStyle(lot, styleId);
            SaveKeepStyleJson();
        }

        public void RefreshCensusUI(Census census)
        {
            EnsureCensusUI(census);
            LotUnit lot = GetCurrentLot(census);
            if (lot == null) return;

            if (census.colorPalette != null)
            {
                if (lotPalettes.TryGetValue(lot.data.lotIndex, out int savedPalette))
                    SyncCensusPalette(census, savedPalette);
                else
                    SetLotPalette(lot, census.colorPalette.value);
            }

            if (censusStyleButtons.TryGetValue(census, out Button styleButton) &&
                TryGetStyleOptions(lot, out List<StyleOption> options))
            {
                options = BuildStyleOptionsWithVariants(lot, options, GetStylePreviewEstates(lot));
                string currentStyle = TryGetCurrentStyleId(lot, out string styleId) ? styleId : null;
                StyleOption current = options.Find(option => option.id == currentStyle);
                keepStyles.TryGetValue(lot.data.lotIndex, out string savedChoice);
                StyleChoice choice = DecodeChoice(savedChoice);
                List<StyleOption> tooltipStyles = choice == null && current != null
                    ? new List<StyleOption> { current } : ChoiceTooltipOptions(choice, options);
                string caption = choice == null && current != null
                    ? StyleItemLabel(current.label) : FormatChoice(choice, options, true);
                SetButtonText(styleButton, caption);
                censusTooltipStyles[census] = tooltipStyles;
                censusStyleTooltips[census] = choice == null && current != null
                    ? FormatStyleTooltip(current.label, current.group) : FormatChoice(choice, options, false);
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
            if (lot == null || committingStyleChoices.Contains(lot.data.lotIndex) || !keepStyles.ContainsKey(lot.data.lotIndex)) return;
            if (TryGetCurrentStyleId(lot, out string styleId))
            {
                string savedChoice = keepStyles[lot.data.lotIndex];
                if (ChoiceMatchesStyle(savedChoice, lot, styleId)) return;
                keepStyles[lot.data.lotIndex] = ChoiceForStyle(lot, styleId);
            }
            SaveKeepStyleJson();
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
            if (registered && keepStyles.TryGetValue(lot.data.lotIndex, out string fixedStyle))
            {
                wanted = fixedStyle;
            }
            else if (registered && pendingStyles.TryGetValue(lot.data.lotIndex, out string pendingStyle))
            {
                wanted = pendingStyle;
            }
            else if (!registered && LotTool._ != null && IsConstructionMenuActive(LotTool._.lotDesigner))
            {
                wanted = GetConstructionStyle(LotTool._.lotDesigner.selectedRCI);
            }
            else if (registered && lot.data.state == LotState.Provisional && LotTool._ != null && IsConstructionMenuActive(LotTool._.lotDesigner) &&
                lotContexts.TryGetValue(lot.data.lotIndex, out string context) &&
                string.Equals(context, ConstructionContext(LotTool._.lotDesigner), StringComparison.Ordinal))
            {
                wanted = GetConstructionStyle(LotTool._.lotDesigner.selectedRCI);
                if (string.IsNullOrEmpty(wanted)) pendingStyles.Remove(lot.data.lotIndex);
                else pendingStyles[lot.data.lotIndex] = wanted;
                appliedConstructionRevisions[lot] = constructionRevision;
            }

            if (!string.IsNullOrEmpty(wanted)) ApplyChoice(lot, wanted);

            LotDesigner designer = LotTool._ == null ? null : LotTool._.lotDesigner;
            if (designer != null && IsConstructionMenuActive(designer) && designer.selectedRCI == lot.rci &&
                (!registered || lot.data.state == LotState.Provisional) &&
                (!registered || !lotContexts.TryGetValue(lot.data.lotIndex, out string lotContext) ||
                    string.Equals(lotContext, ConstructionContext(designer), StringComparison.Ordinal)))
            {
                int livePalette = designer.colorDropdown == null
                    ? (lot.data.colors != null && lot.data.colors.Length > 0 ? lot.data.colors[0].Item1 : 0)
                    : designer.colorDropdown.value;
                int palette = GetConstructionPalette(designer, livePalette);
                ApplyPaletteToLotData(lot, palette);
                ColorChoice colors = GetConstructionColors(designer);
                ApplyColorChoiceToLotData(lot, palette, colors);
                if (registered && lot.data.state == LotState.Provisional)
                    lotColorChoices[lot.data.lotIndex] = CopyColorChoice(colors);
            }
            else if (registered && lot.data.state == LotState.Built && lotColorChoices.TryGetValue(lot.data.lotIndex, out ColorChoice savedColors) &&
                lotPalettes.TryGetValue(lot.data.lotIndex, out int savedPalette))
            {
                ApplyPaletteToLotData(lot, savedPalette);
                ApplyColorChoiceToLotData(lot, savedPalette, savedColors);
            }
        }

        // Keep the style choice on the game's normal construction path. The
        // entrance patch copies ConstructBlockData when it replaces that body,
        // and invokes this hook itself after PickStyles in that path.
        [HarmonyPatch(typeof(LotBuilding), nameof(LotBuilding.ConstructBlockData))]
        private static class ConstructBlockDataStylePatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                MethodInfo pickStyles = AccessTools.Method(typeof(LotBuilding), nameof(LotBuilding.PickStyles));
                MethodInfo applyStyle = AccessTools.Method(typeof(ConstructBlockDataStylePatch), nameof(ApplySelectedStyle));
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

            private static void ApplySelectedStyle(LotUnit lot)
            {
                try { Instance?.ApplyStyleAfterOriginalPick(lot); }
                catch (Exception) { }
            }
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
            catch (Exception) { }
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
            catch (Exception) { return false; }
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

        private static List<EstateType> GetStylePreviewEstates(LotUnit lot)
        {
            List<EstateType> estates = new List<EstateType>();
            if (lot == null || lot.rci == RCI.S) return estates;

            EstateType baseEstate = EstateUtils.GetDefaultEstate(lot.rci);
            RCI baseRci = EstateUtils.GetRCI(baseEstate);
            EstateType current = baseEstate;
            HashSet<EstateType> seen = new HashSet<EstateType>();
            for (int depth = 0; depth < 8 && seen.Add(current); depth++)
            {
                estates.Add(current);
                EstateType next = EstateUtils.GetEstateAbove(current);
                if (next == current || EstateUtils.GetRCI(next) != baseRci) break;
                current = next;
            }
            return estates;
        }

        private static BuildingSets GetBuildingFamilyForEstate(LotUnit lot, EstateType estate)
        {
            if (lot?.data == null || Assets._ == null) return null;
            byte previousEstate = lot.data.estate;
            try
            {
                lot.data.estate = (byte)estate;
                BuildingSets family = Assets._.GetBuildingSets(lot);
                return family != null && family.estate == estate ? family : null;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                lot.data.estate = previousEstate;
            }
        }

        private static BuildingHeight GetLotBuildingHeight(LotUnit lot)
        {
            if (lot == null || lot.rci == RCI.S) return BuildingHeight.Any;
            if (lot.isHouse) return BuildingHeight.House;
            return lot.estate == EstateType.LC || EstateUtils.IsMediumRise(lot.data.floorsReal, (int)lot.estate)
                ? BuildingHeight.MidRise : BuildingHeight.HighRise;
        }

        private static List<StyleOption> BuildStyleOptionsWithVariants(LotUnit lot, List<StyleOption> currentOptions,
            List<EstateType> previewEstates)
        {
            if (lot == null || currentOptions == null)
                return currentOptions ?? new List<StyleOption>();
            List<EstateType> estates = previewEstates != null && previewEstates.Count > 0
                ? previewEstates : new List<EstateType> { lot.estate };

            StringBuilder cacheKeyBuilder = new StringBuilder();
            try
            {
                BuildingSets activeFamily = Assets._.GetBuildingSets(lot);
                cacheKeyBuilder.Append(SGModBuilding.FamilyKey(activeFamily)).Append('|')
                    .Append((byte)lot.estate).Append('|').Append(lot.data.floorsReal).Append('|');
                foreach (EstateType estate in estates) cacheKeyBuilder.Append((byte)estate).Append(',');
                cacheKeyBuilder.Append('|');
                foreach (StyleOption option in currentOptions) cacheKeyBuilder.Append(option.id).Append(';');
            }
            catch (Exception) { }
            string cacheKey = cacheKeyBuilder.ToString();
            if (!string.IsNullOrEmpty(cacheKey) && styleVariantOptionsCache.TryGetValue(cacheKey, out List<StyleOption> cached))
                return cached;

            List<StyleOption> result = new List<StyleOption>();
            Dictionary<string, StyleOption> byDisplay = new Dictionary<string, StyleOption>(StringComparer.Ordinal);
            BuildingSets[] allFamilies = Assets._?.allBuildingSets;
            if (allFamilies != null)
            {
                foreach (EstateType estate in estates)
                {
                    foreach (BuildingSets family in allFamilies)
                    {
                        if (family == null || family.lod0Sets == null) continue;
                        if (lot.rci == RCI.S)
                        {
                            if (family.service != lot.serviceType) continue;
                        }
                        else if (family.service != ServiceType.None || family.estate != estate) continue;

                        for (int index = 0; index < family.lod0Sets.Length; index++)
                        {
                            Set prefab = family.lod0Sets[index];
                            if (prefab == null) continue;
                            StyleOption display = GetStyleDisplay(prefab, index);
                            string key = StyleDisplayKey(display.group, display.label);
                            if (!byDisplay.TryGetValue(key, out StyleOption option))
                            {
                                option = new StyleOption { label = display.label, group = display.group };
                                byDisplay[key] = option;
                                result.Add(option);
                            }

                            StyleOption heightVariant = new StyleOption
                            {
                                id = SGModBuilding.GetID(family, index),
                                label = display.label,
                                group = display.group,
                                index = index,
                                family = family,
                                estate = estate,
                                hasEstate = true,
                                height = family.height
                            };
                            if (!option.heightVariants.Exists(variant => variant.estate == estate && variant.height == family.height))
                                option.heightVariants.Add(heightVariant);

                            if (family == Assets._.GetBuildingSets(lot) && estate == (EstateType)lot.data.estate)
                            {
                                option.id = heightVariant.id;
                                option.index = index;
                                option.family = family;
                                option.estate = estate;
                                option.hasEstate = true;
                                option.height = family.height;
                            }
                        }
                    }
                }
            }

            // Keep the game's floor-based family choice for actual style application and income previews.
            foreach (EstateType estate in estates)
            {
                BuildingSets family = GetBuildingFamilyForEstate(lot, estate);
                if (family?.lod0Sets == null) continue;
                for (int index = 0; index < family.lod0Sets.Length; index++)
                {
                    Set prefab = family.lod0Sets[index];
                    if (prefab == null) continue;
                    StyleOption display = GetStyleDisplay(prefab, index);
                    if (!byDisplay.TryGetValue(StyleDisplayKey(display.group, display.label), out StyleOption option)) continue;
                    if (option.variants.Exists(variant => variant.estate == estate)) continue;
                    StyleOption variantOption = new StyleOption
                    {
                        id = SGModBuilding.GetID(family, index), label = display.label, group = display.group,
                        index = index, family = family, estate = estate, hasEstate = true, height = family.height
                    };
                    option.variants.Add(variantOption);
                    if (estate == (EstateType)lot.data.estate)
                    {
                        option.id = variantOption.id;
                        option.index = index;
                        option.family = family;
                        option.estate = estate;
                        option.hasEstate = true;
                        option.height = family.height;
                    }
                }
            }

            // Preserve options from the active family if a mod family lookup
            // temporarily failed for one of the other income classes.
            foreach (StyleOption current in currentOptions)
            {
                string key = StyleDisplayKey(current.group, current.label);
                if (!byDisplay.TryGetValue(key, out StyleOption option))
                {
                    option = new StyleOption
                    {
                        id = current.id,
                        label = current.label,
                        group = current.group,
                        index = current.index,
                        family = current.family,
                        height = current.family == null ? BuildingHeight.Any : current.family.height
                    };
                    byDisplay[key] = option;
                    result.Add(option);
                }
                EstateType currentEstate = (EstateType)lot.data.estate;
                if (!option.variants.Exists(variant => variant.estate == currentEstate))
                {
                    option.variants.Add(new StyleOption
                    {
                        id = current.id,
                        label = current.label,
                        group = current.group,
                        index = current.index,
                        family = current.family,
                        estate = currentEstate,
                        hasEstate = true,
                        height = current.family == null ? BuildingHeight.Any : current.family.height
                    });
                    option.heightVariants.Add(new StyleOption
                    {
                        id = current.id, label = current.label, group = current.group, index = current.index,
                        family = current.family, estate = currentEstate, hasEstate = true,
                        height = current.family == null ? BuildingHeight.Any : current.family.height
                    });
                    option.id = current.id;
                    option.index = current.index;
                    option.family = current.family;
                    option.estate = currentEstate;
                    option.hasEstate = true;
                }
            }
            result.Sort(CompareStyleOptions);
            foreach (StyleOption option in result) option.previewEstates = estates;
            if (!string.IsNullOrEmpty(cacheKey)) styleVariantOptionsCache[cacheKey] = result;
            return result;
        }

        private static int CompareStyleOptions(StyleOption left, StyleOption right)
        {
            bool leftBuiltIn = string.Equals(left?.group, BuiltInGroupName, StringComparison.OrdinalIgnoreCase);
            bool rightBuiltIn = string.Equals(right?.group, BuiltInGroupName, StringComparison.OrdinalIgnoreCase);
            if (leftBuiltIn != rightBuiltIn) return leftBuiltIn ? -1 : 1;
            int groupOrder = StringComparer.OrdinalIgnoreCase.Compare(left?.group ?? string.Empty, right?.group ?? string.Empty);
            if (groupOrder != 0) return groupOrder;
            int styleOrder = StringComparer.OrdinalIgnoreCase.Compare(StyleItemLabel(left?.label), StyleItemLabel(right?.label));
            if (styleOrder != 0) return styleOrder;
            return StringComparer.Ordinal.Compare(left?.id ?? string.Empty, right?.id ?? string.Empty);
        }

        private static StyleOption GetStyleVariant(StyleOption option, EstateType estate, BuildingHeight height)
        {
            if (option == null) return null;
            StyleOption exact = option.heightVariants.Find(variant => variant.hasEstate && variant.estate == estate && variant.height == height);
            if (exact != null) return exact;
            if (height != BuildingHeight.Any)
            {
                ServiceType service = option.family == null ? ServiceType.None : option.family.service;
                if (service != ServiceType.None) return option.heightVariants.Find(variant => variant.hasEstate && variant.estate == estate);
                if (HasExactStyleFamily(estate, height, service)) return null;
                return option.heightVariants.Find(variant => variant.hasEstate && variant.estate == estate && variant.height == BuildingHeight.Any);
            }
            return null;
        }

        private static bool HasExactStyleFamily(EstateType estate, BuildingHeight height, ServiceType service)
        {
            BuildingSets[] families = Assets._?.allBuildingSets;
            if (families == null) return false;
            if (!ReferenceEquals(families, cachedStyleFamilies))
            {
                cachedStyleFamilies = families;
                cachedExactFamilyKeys.Clear();
                foreach (BuildingSets family in families)
                    if (family != null && family.service == ServiceType.None && family.height != BuildingHeight.Any)
                        cachedExactFamilyKeys.Add(((byte)family.estate) + ":" + ((byte)family.height));
            }
            return service == ServiceType.None && cachedExactFamilyKeys.Contains(((byte)estate) + ":" + ((byte)height));
        }

        private static bool IsStyleVisible(StyleOption option, StylePicker picker)
        {
            if (option == null || picker == null) return false;
            List<EstateType> estates = picker.incomeFilter.HasValue
                ? new List<EstateType> { picker.incomeFilter.Value }
                : picker.previewEstates;
            if (estates == null || estates.Count == 0)
                estates = option.heightVariants.ConvertAll(variant => variant.estate).Distinct().ToList();
            BuildingHeight[] heights = picker.heightFilter.HasValue
                ? new[] { picker.heightFilter.Value }
                : new[] { BuildingHeight.MidRise, BuildingHeight.House, BuildingHeight.HighRise };
            foreach (EstateType estate in estates)
                foreach (BuildingHeight height in heights)
                    if (GetStyleVariant(option, estate, height) != null) return true;
            return false;
        }

        private static bool GroupHasVisibleStyle(StylePicker picker, string group)
        {
            return GetVisibleGroupStyles(picker, group).Count > 0;
        }

        private static List<StyleOption> GetVisibleGroupStyles(StylePicker picker, string group)
        {
            return picker?.options == null ? new List<StyleOption>() :
                picker.options.FindAll(option => option != null && !option.isDefault && option.group == group &&
                    IsStyleVisible(option, picker));
        }

        private static StyleOption GetPreferredPreviewVariant(StyleOption option, StylePicker picker)
        {
            if (option == null || picker == null) return null;
            List<EstateType> estates;
            if (picker.incomeFilter.HasValue) estates = new List<EstateType> { picker.incomeFilter.Value };
            else
            {
                estates = picker.previewEstates == null ? new List<EstateType>() : new List<EstateType>(picker.previewEstates);
                if (estates.Count == 3)
                {
                    EstateType middle = estates[1];
                    estates.RemoveAt(1);
                    estates.Insert(0, middle);
                }
            }
            if (estates.Count == 0)
                foreach (StyleOption variant in option.heightVariants)
                    if (!estates.Contains(variant.estate)) estates.Add(variant.estate);

            BuildingHeight[] heights = picker.heightFilter.HasValue
                ? new[] { picker.heightFilter.Value }
                : new[] { BuildingHeight.MidRise, BuildingHeight.House, BuildingHeight.HighRise };
            if (picker.incomeFilter.HasValue)
            {
                foreach (BuildingHeight height in heights)
                {
                    StyleOption match = GetStyleVariant(option, picker.incomeFilter.Value, height);
                    if (match != null) return match;
                }
                return null;
            }
            foreach (EstateType estate in estates)
                foreach (BuildingHeight height in heights)
                {
                    StyleOption match = GetStyleVariant(option, estate, height);
                    if (match != null) return match;
                }
            return null;
        }

        private static string StyleVariantLabel(EstateType estate, List<EstateType> estates)
        {
            if (estates == null || estates.Count <= 0) return string.Empty;
            int index = estates.IndexOf(estate);
            if (index < 0) return estate.ToString();
            if (EstateUtils.GetRCI(estate) == RCI.R)
                return index == 0 ? "low" : index == 1 ? "mid" : "high";
            return index == 0 ? "simple" : "advanced";
        }

        private static string StyleAvailabilitySuffix(StyleOption option, List<EstateType> estates)
        {
            if (option == null) return string.Empty;
            string incomeSuffix = string.Empty;
            if (estates != null && estates.Count > 1)
            {
                List<string> availableIncome = new List<string>();
                foreach (EstateType estate in estates)
                    if (new[] { BuildingHeight.House, BuildingHeight.MidRise, BuildingHeight.HighRise }
                        .Any(height => GetStyleVariant(option, estate, height) != null))
                        availableIncome.Add(StyleVariantLabel(estate, estates));
                if (availableIncome.Count > 0 && availableIncome.Count < estates.Count)
                    incomeSuffix = " (" + string.Join(", ", availableIncome) + ")";
            }

            string heightSuffix = string.Empty;
            List<EstateType> possibleEstates = estates != null && estates.Count > 0
                ? estates : option.heightVariants.ConvertAll(variant => variant.estate).Distinct().ToList();
            BuildingHeight[] heights = { BuildingHeight.House, BuildingHeight.MidRise, BuildingHeight.HighRise };
            List<string> availableHeights = new List<string>();
            foreach (BuildingHeight height in heights)
                if (possibleEstates.Exists(estate => GetStyleVariant(option, estate, height) != null))
                    availableHeights.Add(HeightFilterLabel(height));
            if (availableHeights.Count > 0 && availableHeights.Count < heights.Length)
                heightSuffix = " (" + string.Join(", ", availableHeights) + ")";
            return incomeSuffix + heightSuffix;
        }

        private static string FormatStylePickerCaption(StyleOption option, List<EstateType> estates)
        {
            string name = StyleItemLabel(option?.label);
            string suffix = StyleAvailabilitySuffix(option, estates).Trim();
            if (string.IsNullOrEmpty(suffix)) return name;
            return name + "\n" + suffix.Replace(") (", ")\n(");
        }

        private static string GroupAvailabilitySuffix(List<StyleOption> options, string group, List<EstateType> estates)
        {
            if (options == null) return string.Empty;
            List<StyleOption> groupOptions = options.FindAll(option => option.group == group && !option.isDefault);
            if (groupOptions.Count == 0) return string.Empty;
            return StyleAvailabilitySuffixForGroup(groupOptions, estates);
        }

        private static string StyleAvailabilitySuffixForGroup(List<StyleOption> options, List<EstateType> estates)
        {
            string incomeSuffix = string.Empty;
            if (estates != null && estates.Count > 1)
            {
                List<string> availableIncome = new List<string>();
                foreach (EstateType estate in estates)
                    if (options.Exists(option => new[] { BuildingHeight.House, BuildingHeight.MidRise, BuildingHeight.HighRise }
                        .Any(height => GetStyleVariant(option, estate, height) != null)))
                        availableIncome.Add(StyleVariantLabel(estate, estates));
                if (availableIncome.Count > 0 && availableIncome.Count < estates.Count)
                    incomeSuffix = " (" + string.Join(", ", availableIncome) + ")";
            }

            List<EstateType> possibleEstates = estates != null && estates.Count > 0
                ? estates : options.SelectMany(option => option.heightVariants).Select(variant => variant.estate).Distinct().ToList();
            BuildingHeight[] heights = { BuildingHeight.House, BuildingHeight.MidRise, BuildingHeight.HighRise };
            List<string> availableHeights = new List<string>();
            foreach (BuildingHeight height in heights)
                if (possibleEstates.Exists(estate => options.Exists(option => GetStyleVariant(option, estate, height) != null)))
                    availableHeights.Add(HeightFilterLabel(height));
            string heightSuffix = availableHeights.Count > 0 && availableHeights.Count < heights.Length
                ? " (" + string.Join(", ", availableHeights) + ")" : string.Empty;
            return incomeSuffix + heightSuffix;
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
            string normalizedName = StyleItemLabel(name);
            string normalizedGroup = NormalStyleName(group);
            return string.IsNullOrEmpty(normalizedGroup) ? normalizedName : normalizedGroup + "\n" + normalizedName;
        }

        private ToolTipTrigger ResolveStyleTooltipTrigger(ToolTip tooltip, string rawText)
        {
            if (tooltip == null) return null;
            if (tooltip.hovered != null && styleTooltipOptions.ContainsKey(tooltip.hovered)) return tooltip.hovered;
            if (tooltip.targetRect != null)
            {
                foreach (ToolTipTrigger trigger in styleTooltipOptions.Keys)
                    if (trigger != null && trigger.isActiveAndEnabled && trigger.targetRect == tooltip.targetRect)
                        return trigger;
            }
            foreach (KeyValuePair<LotDesigner, ConstructionUi> pair in constructionUIs)
            {
                ConstructionUi ui = pair.Value;
                if (ui?.button == null || !ui.button.gameObject.activeInHierarchy ||
                    !string.Equals(ui.tooltip, rawText, StringComparison.Ordinal)) continue;
                foreach (ToolTipTrigger trigger in ui.button.GetComponentsInChildren<ToolTipTrigger>(true))
                    if (trigger != null && styleTooltipOptions.ContainsKey(trigger)) return trigger;
            }
            return null;
        }

        private void ShowStyleTooltipPreview(ToolTip tooltip, ToolTipTrigger triggerOverride = null, string rawText = null)
        {
            if (tooltip == null) return;
            ToolTipTrigger hovered = triggerOverride ?? ResolveStyleTooltipTrigger(tooltip, rawText);
            if (hovered == null || !styleTooltipOptions.TryGetValue(hovered, out Func<List<StyleOption>> getOptions))
            {
                HideStyleTooltipPreview(tooltip, immediate: true);
                return;
            }
            List<StyleOption> suppliedOptions = getOptions?.Invoke();
            if (suppliedOptions == null)
            {
                HideStyleTooltipPreview(tooltip, immediate: true);
                return;
            }
            List<StyleOption> options = suppliedOptions.FindAll(option => option != null &&
                ((!string.IsNullOrEmpty(option.id) && option.family != null) || option.variants.Count > 0 || option.heightVariants.Count > 0));
            bool allVariants = styleTooltipAllVariants.Contains(hovered);
            if (options.Count == 0)
            {
                HideStyleTooltipPreview(tooltip, immediate: true);
                return;
            }

            bool groupPreview = (styleTooltipGroupSelection.TryGetValue(hovered, out Func<bool> isGroup) && isGroup()) || options.Count > 1;
            TooltipPaletteState paletteState = styleTooltipPalettes.TryGetValue(hovered, out Func<TooltipPaletteState> getPalette)
                ? getPalette?.Invoke() : null;
            string paletteKey = paletteState == null ? "none" : paletteState.paletteIndex + ":" + paletteState.primaryColor + ":" + paletteState.secondaryColor;
            string heading = GetStyleTooltipGroupHeading(options);
            string previewKey = heading + "|" + (groupPreview ? "group|" : "style|") + (allVariants ? "all-variants|" : "filtered-variants|") + paletteKey + "|" +
                string.Join("|", options.ConvertAll(StyleOptionPreviewKey));
            StyleTooltipPreview state = GetStyleTooltipPreview(tooltip);
            state.owner = hovered;
            if (state.key == previewKey && state.panel != null && state.panel.gameObject.activeSelf) return;
            if (state.panel != null)
            {
                UnityEngine.Object.Destroy(state.panel.gameObject);
                state.panel = null;
            }
            if (!state.nativeStateCaptured)
            {
                state.nativeTextEnabled = tooltip.text != null && tooltip.text.enabled;
                state.nativeBackgroundEnabled = tooltip.backgroundImage != null && tooltip.backgroundImage.enabled;
                state.nativeStateCaptured = true;
            }
            if (tooltip.text != null) tooltip.text.enabled = false;
            if (tooltip.backgroundImage != null) tooltip.backgroundImage.enabled = false;
            state.key = previewKey;
            RectTransform canvasRect = tooltip.canvasRect;
            if (canvasRect == null)
            {
                HideStyleTooltipPreview(tooltip, immediate: true);
                return;
            }
            const float tileGap = 16f;
            float screenAspect = canvasRect.rect.width / Mathf.Max(1f, canvasRect.rect.height);
            float maxPanelHeight = Mathf.Max(240f, canvasRect.rect.height - 48f);
            float maxPanelWidth = Mathf.Min(canvasRect.rect.width - 48f, maxPanelHeight * screenAspect);
            float paletteHeight = paletteState == null ? 0f : 136f;
            List<StyleTooltipCard> cards = new List<StyleTooltipCard>();
            foreach (StyleOption option in options)
            {
                cards.Add(new StyleTooltipCard { option = option, modelGroups = GroupIdenticalIncomeModels(option, allVariants) });
            }
            StyleTooltipLayout layout = CalculateStyleTooltipLayout(cards, heading, paletteState, canvasRect,
                maxPanelWidth, maxPanelHeight, screenAspect, paletteHeight, tileGap);
            float panelWidth = layout.panelWidth;
            float panelHeight = layout.panelHeight;
            float titleHeight = layout.titleHeight;
            float topOffset = layout.topOffset;
            float previewSize = layout.previewSize;
            float tileHeight = layout.tileHeight;
            float contentHeight = layout.contentHeight;
            List<List<StyleTooltipCard>> flowRows = layout.rows;
            List<float> flowRowWidths = layout.rowWidths;
            float availableWidth = panelWidth - 64f;
            for (int rowIndex = 0; rowIndex < flowRows.Count; rowIndex++)
            {
                float rowOffset = Mathf.Max(0f, (availableWidth - flowRowWidths[rowIndex]) * .5f);
                foreach (StyleTooltipCard card in flowRows[rowIndex]) card.x += rowOffset;
            }
            GameObject panelObject = new GameObject("Keep Style Tooltip Overlay", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(CanvasGroup));
            panelObject.transform.SetParent(canvasRect, false);
            state.panel = panelObject.GetComponent<RectTransform>();
            state.panel.anchorMin = new Vector2(.5f, .5f);
            state.panel.anchorMax = new Vector2(.5f, .5f);
            state.panel.pivot = new Vector2(.5f, .5f);
            state.panel.anchoredPosition = Vector2.zero;
            state.panel.sizeDelta = new Vector2(panelWidth, panelHeight);
            Image backgroundImage = panelObject.GetComponent<Image>();
            backgroundImage.sprite = GetSolidTooltipSprite();
            backgroundImage.color = new Color(.018f, .035f, .042f, 1f);
            backgroundImage.type = Image.Type.Simple;
            backgroundImage.raycastTarget = false;
            CanvasGroup overlayGroup = panelObject.GetComponent<CanvasGroup>();
            overlayGroup.alpha = 1f;
            overlayGroup.blocksRaycasts = false;
            overlayGroup.interactable = false;
            Canvas overlay = panelObject.AddComponent<Canvas>();
            overlay.overrideSorting = true;
            Canvas rootCanvas = canvasRect.GetComponent<Canvas>();
            overlay.sortingLayerID = rootCanvas == null ? 0 : rootCanvas.sortingLayerID;
            overlay.sortingOrder = (rootCanvas == null ? 0 : rootCanvas.sortingOrder) + 10;

            CreateStyleTooltipHeading(state.panel, heading, titleHeight);
            if (paletteState != null) CreateStyleTooltipPaletteRow(state.panel, paletteState, titleHeight);

            GameObject contentObject = new GameObject("Style Tooltip Preview Content", typeof(RectTransform));
            contentObject.transform.SetParent(state.panel, false);
            state.content = contentObject.GetComponent<RectTransform>();
            state.content.anchorMin = new Vector2(0, 1);
            state.content.anchorMax = new Vector2(1, 1);
            state.content.pivot = new Vector2(.5f, 1);
            state.content.anchoredPosition = new Vector2(0, -topOffset);
            state.content.sizeDelta = new Vector2(-32, contentHeight);

            foreach (List<StyleTooltipCard> row in flowRows)
            {
                foreach (StyleTooltipCard card in row)
                {
                    RectTransform tile = CreateStyleTooltipTile(state.content, card, tileHeight, previewSize);
                    RectTransform previewPanel = state.panel;
                    for (int modelIndex = 0; modelIndex < card.modelGroups.Count; modelIndex++)
                    {
                        StyleOption variant = card.modelGroups[modelIndex][0];
                        Image preview = tile.Find("Preview " + modelIndex)?.GetComponent<Image>();
                        if (preview == null) continue;
                        RequestStylePreview(variant, sprite =>
                        {
                            if (sprite == null || preview == null || state.panel != previewPanel) return;
                            preview.sprite = sprite;
                            preview.color = Color.white;
                            preview.preserveAspect = true;
                        });
                    }
                }
            }
        }

        private static StyleTooltipLayout CalculateStyleTooltipLayout(List<StyleTooltipCard> cards, string heading,
            TooltipPaletteState paletteState, RectTransform canvasRect, float maxPanelWidth, float maxPanelHeight,
            float screenAspect, float paletteHeight, float tileGap)
        {
            float paletteWidth = 0f;
            if (paletteState != null && ColorManager._?.wallColorSets != null &&
                paletteState.paletteIndex >= 0 && paletteState.paletteIndex < ColorManager._.wallColorSets.Length)
            {
                ColorSet palette = ColorManager._.wallColorSets[paletteState.paletteIndex];
                int colorCount = palette?.colorSet?.Length ?? 0;
                if (colorCount > 0) paletteWidth = 48f + (colorCount - 1) * 54f + 48f;
            }

            for (float previewSize = 256f; previewSize >= 8f; previewSize -= 8f)
            {
                float tileHeight = previewSize + 144f;
                float widestCard = 0f;
                foreach (StyleTooltipCard card in cards)
                    widestCard = Mathf.Max(widestCard, previewSize * Mathf.Max(1, card.modelGroups.Count));
                float minWidth = Mathf.Max(400f, widestCard + 64f, paletteWidth + 16f);
                if (minWidth > maxPanelWidth) continue;

                for (float panelWidth = minWidth; panelWidth <= maxPanelWidth + .1f; panelWidth += 16f)
                {
                    float titleHeight = GetStyleTooltipHeadingHeight(heading, panelWidth, canvasRect.rect.height);
                    float topOffset = titleHeight + paletteHeight + 8f;
                    List<float> rowWidths;
                    List<List<StyleTooltipCard>> rows = PackStyleTooltipCards(cards, previewSize, tileHeight,
                        panelWidth - 64f, tileGap, out rowWidths);
                    float contentHeight = rows.Count * tileHeight + Mathf.Max(0, rows.Count - 1) * tileGap;
                    float requiredHeight = topOffset + contentHeight + 16f;
                    float panelHeight = panelWidth / Mathf.Max(.1f, screenAspect);
                    if (requiredHeight <= panelHeight && panelHeight <= maxPanelHeight + .1f)
                    {
                        return new StyleTooltipLayout
                        {
                            panelWidth = panelWidth,
                            panelHeight = panelHeight,
                            titleHeight = titleHeight,
                            topOffset = topOffset,
                            previewSize = previewSize,
                            tileHeight = tileHeight,
                            contentHeight = contentHeight,
                            rows = rows,
                            rowWidths = rowWidths
                        };
                    }
                }
            }

            // The smallest preview is the last-resort fit for unusually large style groups.
            float fallbackPreviewSize = 8f;
            float fallbackTileHeight = fallbackPreviewSize + 144f;
            float fallbackTitleHeight = GetStyleTooltipHeadingHeight(heading, maxPanelWidth, canvasRect.rect.height);
            float fallbackTopOffset = fallbackTitleHeight + paletteHeight + 8f;
            List<float> fallbackRowWidths;
            List<List<StyleTooltipCard>> fallbackRows = PackStyleTooltipCards(cards, fallbackPreviewSize,
                fallbackTileHeight, maxPanelWidth - 64f, tileGap, out fallbackRowWidths);
            float fallbackContentHeight = fallbackRows.Count * fallbackTileHeight + Mathf.Max(0, fallbackRows.Count - 1) * tileGap;
            float fallbackRequiredHeight = fallbackTopOffset + fallbackContentHeight + 16f;
            float fallbackHeight = Mathf.Max(maxPanelWidth / Mathf.Max(.1f, screenAspect), fallbackRequiredHeight);
            return new StyleTooltipLayout
            {
                panelWidth = maxPanelWidth,
                panelHeight = fallbackHeight,
                titleHeight = fallbackTitleHeight,
                topOffset = fallbackTopOffset,
                previewSize = fallbackPreviewSize,
                tileHeight = fallbackTileHeight,
                contentHeight = fallbackContentHeight,
                rows = fallbackRows,
                rowWidths = fallbackRowWidths
            };
        }
        private static List<List<StyleTooltipCard>> PackStyleTooltipCards(List<StyleTooltipCard> cards,
            float previewSize, float tileHeight, float availableWidth, float tileGap, out List<float> rowWidths)
        {
            List<List<StyleTooltipCard>> rows = new List<List<StyleTooltipCard>>();
            rowWidths = new List<float>();
            foreach (StyleTooltipCard card in cards)
            {
                card.width = previewSize * Mathf.Max(1, card.modelGroups.Count);
                if (rows.Count == 0 || rowWidths[rowWidths.Count - 1] + tileGap + card.width > availableWidth)
                {
                    rows.Add(new List<StyleTooltipCard>());
                    rowWidths.Add(0f);
                }
                int rowIndex = rows.Count - 1;
                float x = rowWidths[rowIndex] == 0f ? 0f : rowWidths[rowIndex] + tileGap;
                card.x = x;
                card.y = rowIndex * (tileHeight + tileGap);
                rows[rowIndex].Add(card);
                rowWidths[rowIndex] = x + card.width;
            }
            return rows;
        }

        private static List<List<StyleOption>> GroupIdenticalIncomeModels(StyleOption option, bool allVariants = false)
        {
            List<List<StyleOption>> groups = new List<List<StyleOption>>();
            List<StyleOption> variants = GetPossibleStylePreviewVariants(option, allVariants);
            foreach (StyleOption variant in variants)
            {
                List<StyleOption> match = groups.Find(group => group.Count > 0 && SameStyleModel(group[0], variant));
                if (match == null)
                {
                    match = new List<StyleOption>();
                    groups.Add(match);
                }
                match.Add(variant);
            }
            return groups;
        }

        private static List<StyleOption> GetPossibleStylePreviewVariants(StyleOption option, bool allVariants = false)
        {
            List<StyleOption> result = new List<StyleOption>();
            if (option == null) return result;
            if (option.heightVariants == null || option.heightVariants.Count == 0)
            {
                if (option.variants != null && option.variants.Count > 0) result.AddRange(option.variants);
                else if (!string.IsNullOrEmpty(option.id) && option.family != null) result.Add(option);
                return result;
            }

            if (allVariants)
            {
                foreach (StyleOption variant in option.heightVariants)
                    if (variant != null && !string.IsNullOrEmpty(variant.id) && variant.family != null &&
                        !result.Exists(existing => existing.estate == variant.estate && existing.id == variant.id))
                        result.Add(variant);
                return result;
            }

            bool serviceFamily = option.heightVariants.Exists(variant => variant.family != null && variant.family.service != ServiceType.None);
            if (serviceFamily)
            {
                foreach (StyleOption variant in option.heightVariants)
                    if (!result.Exists(existing => existing.estate == variant.estate && existing.id == variant.id)) result.Add(variant);
                return result;
            }

            List<EstateType> estates = new List<EstateType>();
            foreach (StyleOption variant in option.heightVariants)
                if (variant != null && !estates.Contains(variant.estate)) estates.Add(variant.estate);
            BuildingHeight[] concreteHeights = { BuildingHeight.House, BuildingHeight.MidRise, BuildingHeight.HighRise };
            foreach (EstateType estate in estates)
            {
                foreach (BuildingHeight height in concreteHeights)
                {
                    StyleOption selected = GetStyleVariant(option, estate, height);
                    if (selected == null) continue;
                    result.Add(new StyleOption
                    {
                        id = selected.id,
                        label = selected.label,
                        group = selected.group,
                        index = selected.index,
                        family = selected.family,
                        estate = estate,
                        height = height,
                        hasEstate = true,
                        previewEstates = option.previewEstates
                    });
                }

            }
            return result;
        }

        private static string StyleVariantComboLabel(StyleOption variant, List<EstateType> estates)
        {
            string income = StyleVariantLabel(variant.estate, estates);
            if (variant.family != null && variant.family.service != ServiceType.None) return income;
            return income + " / " + HeightFilterLabel(variant.height);
        }

        private static Set GetStylePrefab(StyleOption option)
        {
            return option?.family?.lod0Sets != null && option.index >= 0 && option.index < option.family.lod0Sets.Length
                ? option.family.lod0Sets[option.index] : null;
        }

        private static bool SameStyleModel(StyleOption left, StyleOption right)
        {
            Set leftSet = GetStylePrefab(left);
            Set rightSet = GetStylePrefab(right);
            if (leftSet == null || rightSet == null) return false;
            if (ReferenceEquals(leftSet, rightSet)) return true;
            if (leftSet.material != rightSet.material) return false;
            bool hasSections = false;
            for (int subset = 0; subset < Set.SubSetCount; subset++)
            {
                GameObject[] leftSections = leftSet.GetSubSetArray(subset);
                GameObject[] rightSections = rightSet.GetSubSetArray(subset);
                if (leftSections == null || rightSections == null)
                {
                    if (leftSections != rightSections) return false;
                    continue;
                }
                if (leftSections.Length != rightSections.Length) return false;
                if (leftSections.Length > 0) hasSections = true;
                for (int section = 0; section < leftSections.Length; section++)
                    if (!ReferenceEquals(leftSections[section], rightSections[section])) return false;
            }
            return hasSections;
        }

        private static string StyleOptionPreviewKey(StyleOption option)
        {
            StringBuilder key = new StringBuilder();
            foreach (StyleOption variant in option?.heightVariants ?? new List<StyleOption>())
            {
                if (variant == null) continue;
                key.Append((byte)variant.estate).Append(':').Append((byte)variant.height).Append(':')
                    .Append(StylePreviewFamilyKey(variant.family)).Append(':').Append(variant.id).Append(';');
            }
            if (option != null && option.variants.Count > 0)
            {
                foreach (StyleOption variant in option.variants)
                {
                    if (variant == null) continue;
                    key.Append((byte)variant.estate).Append(':').Append(StylePreviewFamilyKey(variant.family))
                        .Append(':').Append(variant.id).Append(';');
                }
            }
            else if (option != null)
            {
                key.Append(StylePreviewFamilyKey(option.family)).Append(':').Append(option.id);
            }
            return option?.group + "/" + option?.label + "=" + key;
        }

        private static string StylePreviewFamilyKey(BuildingSets family)
        {
            return family == null ? "no-family" : SGModBuilding.FamilyKey(family);
        }

        private StyleTooltipPreview GetStyleTooltipPreview(ToolTip tooltip)
        {
            if (styleTooltipImages.TryGetValue(tooltip, out StyleTooltipPreview existing)) return existing;
            StyleTooltipPreview state = new StyleTooltipPreview();
            styleTooltipImages[tooltip] = state;
            return state;
        }

        private static Sprite GetSolidTooltipSprite()
        {
            if (solidTooltipSprite != null) return solidTooltipSprite;
            Texture2D texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.SetPixel(0, 0, Color.white);
            texture.Apply();
            solidTooltipSprite = Sprite.Create(texture, new Rect(0, 0, 1, 1), new Vector2(.5f, .5f), 1f);
            solidTooltipSprite.hideFlags = HideFlags.HideAndDontSave;
            return solidTooltipSprite;
        }

        private static float GetStyleTooltipHeadingHeight(string text, float panelWidth, float canvasHeight)
        {
            TMP_Text sample = ToolTip._ == null ? null : ToolTip._.text;
            if (sample == null || string.IsNullOrEmpty(text)) return 60;
            float oldFontSize = sample.fontSize;
            bool oldAutoSizing = sample.enableAutoSizing;
            bool oldWordWrapping = sample.enableWordWrapping;
            sample.fontSize = 36;
            sample.enableAutoSizing = false;
            sample.enableWordWrapping = true;
            float maxHeight = Mathf.Max(60, canvasHeight - 200);
            float preferredHeight = sample.GetPreferredValues(text, Mathf.Max(120, panelWidth - 64), maxHeight).y;
            sample.fontSize = oldFontSize;
            sample.enableAutoSizing = oldAutoSizing;
            sample.enableWordWrapping = oldWordWrapping;
            return Mathf.Clamp(preferredHeight + 20, 60, maxHeight);
        }

        private static string GetStyleTooltipGroupHeading(List<StyleOption> options)
        {
            List<string> groups = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (options != null)
            {
                foreach (StyleOption option in options)
                {
                    string group = NormalStyleName(option?.group);
                    if (!string.IsNullOrWhiteSpace(group) && seen.Add(group)) groups.Add(group);
                }
            }
            return string.Join(", ", groups);
        }

        private static void CreateStyleTooltipHeading(RectTransform parent, string text, float height)
        {
            GameObject headingObject = UnityEngine.Object.Instantiate(ToolTip._.text.gameObject, parent, false);
            headingObject.name = "Style Tooltip Heading";
            TMP_Text heading = headingObject.GetComponent<TMP_Text>();
            heading.enabled = true;
            heading.text = text;
            heading.color = Color.white;
            heading.fontStyle = (heading.fontStyle & ~(FontStyles.UpperCase | FontStyles.SmallCaps)) | FontStyles.Bold;
            heading.fontSize = 36;
            heading.enableAutoSizing = false;
            heading.enableWordWrapping = true;
            heading.overflowMode = TextOverflowModes.Overflow;
            heading.alignment = TextAlignmentOptions.MidlineLeft;
            heading.raycastTarget = false;
            RectTransform rect = heading.rectTransform;
            rect.anchorMin = new Vector2(0, 1);
            rect.anchorMax = new Vector2(1, 1);
            rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(32, -6);
            rect.sizeDelta = new Vector2(-64, height - 12);
            LayoutElement layout = heading.GetComponent<LayoutElement>();
            if (layout != null) layout.ignoreLayout = true;
        }

        private static void CreateStyleTooltipPaletteRow(RectTransform parent, TooltipPaletteState state, float topOffset)
        {
            if (parent == null || state == null || ColorManager._?.wallColorSets == null ||
                state.paletteIndex < 0 || state.paletteIndex >= ColorManager._.wallColorSets.Length) return;
            ColorSet palette = ColorManager._.wallColorSets[state.paletteIndex];
            if (palette?.colorSet == null) return;

            GameObject rowObject = new GameObject("Selected Palette", typeof(RectTransform));
            rowObject.transform.SetParent(parent, false);
            RectTransform row = rowObject.GetComponent<RectTransform>();
            row.anchorMin = new Vector2(0, 1);
            row.anchorMax = new Vector2(1, 1);
            row.pivot = new Vector2(0, 1);
            row.anchoredPosition = new Vector2(0, -topOffset);
            row.sizeDelta = new Vector2(-16, 136);

            const float dotSize = 48;
            const float dotStep = 54;
            const float firstDotX = 48;
            for (int i = 0; i < palette.colorSet.Length; i++)
            {
                GameObject dotObject = new GameObject("Palette color " + (i + 1), typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                dotObject.transform.SetParent(row, false);
                RectTransform dotRect = dotObject.GetComponent<RectTransform>();
                dotRect.anchorMin = new Vector2(0, 1);
                dotRect.anchorMax = new Vector2(0, 1);
                dotRect.pivot = new Vector2(.5f, .5f);
                dotRect.anchoredPosition = new Vector2(firstDotX + i * dotStep, -68);
                dotRect.sizeDelta = new Vector2(dotSize, dotSize);
                Image dot = dotObject.GetComponent<Image>();
                dot.sprite = GetPaletteSwatchSprite();
                dot.preserveAspect = true;
                dot.raycastTarget = false;
                dot.color = palette.colorSet[i];
            }

            AddColorArrow(row, state.primaryColor, palette.colorSet.Length, firstDotX, dotStep, false);
            AddColorArrow(row, state.secondaryColor, palette.colorSet.Length, firstDotX, dotStep, true);

            GameObject labelObject = UnityEngine.Object.Instantiate(ToolTip._.text.gameObject, row, false);
            labelObject.name = "Palette Name";
            TMP_Text label = labelObject.GetComponent<TMP_Text>();
            label.enabled = true;
            label.text = NormalStyleName(string.IsNullOrEmpty(palette.paletteName) ? "Color scheme" : palette.paletteName);
            label.fontStyle &= ~(FontStyles.UpperCase | FontStyles.SmallCaps);
            label.color = Color.white;
            label.fontSize = 44;
            label.enableAutoSizing = false;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.raycastTarget = false;
            RectTransform labelRect = label.rectTransform;
            labelRect.anchorMin = new Vector2(0, 0);
            labelRect.anchorMax = new Vector2(1, 1);
            labelRect.offsetMin = new Vector2(firstDotX + palette.colorSet.Length * dotStep + 20, 12);
            labelRect.offsetMax = new Vector2(-16, -12);
            LayoutElement layout = label.GetComponent<LayoutElement>();
            if (layout != null) layout.ignoreLayout = true;
        }

        private static void AddColorArrow(RectTransform parent, int colorIndex, int colorCount,
            float firstDotX, float dotStep, bool secondary)
        {
            if (parent == null || colorIndex < 0 || colorIndex >= colorCount) return;
            GameObject arrowObject = new GameObject(secondary ? "Secondary color" : "Primary color", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            arrowObject.transform.SetParent(parent, false);
            RectTransform arrowRect = arrowObject.GetComponent<RectTransform>();
            arrowRect.anchorMin = new Vector2(0, 1);
            arrowRect.anchorMax = new Vector2(0, 1);
            arrowRect.pivot = new Vector2(.5f, .5f);
            arrowRect.anchoredPosition = new Vector2(firstDotX + colorIndex * dotStep, secondary ? -128 : -8);
            arrowRect.sizeDelta = new Vector2(40, 40);
            Image arrow = arrowObject.GetComponent<Image>();
            arrow.sprite = GetGroupArrow(false);
            arrow.preserveAspect = true;
            arrow.raycastTarget = false;
            arrow.color = new Color(1f, .72f, .28f, 1f);
            if (secondary) arrowRect.localEulerAngles = new Vector3(0, 0, 180);
        }

        private void SyncStyleTooltipOverlay(ToolTip tooltip)
        {
            if (tooltip == null || !styleTooltipImages.TryGetValue(tooltip, out StyleTooltipPreview state) || state.panel == null) return;
            CanvasGroup group = state.panel.GetComponent<CanvasGroup>();
            if (group != null && state.panel.gameObject.activeSelf) group.alpha = 1f;
            if (!state.panel.gameObject.activeSelf) return;
            if (state.owner != null && state.owner.isActiveAndEnabled) return;
            HideStyleTooltipPreview(tooltip, immediate: true);
        }

        private static RectTransform CreateStyleTooltipTile(RectTransform panel, StyleTooltipCard card,
            float tileSize, float previewSize)
        {
            StyleOption option = card.option;
            GameObject tileObject = new GameObject("Style " + option.label, typeof(RectTransform));
            tileObject.transform.SetParent(panel, false);
            RectTransform tile = tileObject.GetComponent<RectTransform>();
            tile.anchorMin = new Vector2(0, 1);
            tile.anchorMax = new Vector2(0, 1);
            tile.pivot = new Vector2(0, 1);
            tile.anchoredPosition = new Vector2(card.x, -card.y);
            tile.sizeDelta = new Vector2(card.width, tileSize);

            for (int modelIndex = 0; modelIndex < card.modelGroups.Count; modelIndex++)
            {
                List<StyleOption> sameModelVariants = card.modelGroups[modelIndex];
                StyleOption variant = sameModelVariants[0];
                float imageX = previewSize * modelIndex;
                float centerX = imageX + previewSize * .5f;
                GameObject previewObject = new GameObject("Preview " + modelIndex, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                previewObject.transform.SetParent(tile, false);
                RectTransform previewRect = previewObject.GetComponent<RectTransform>();
                previewRect.anchorMin = new Vector2(0, 1);
                previewRect.anchorMax = new Vector2(0, 1);
                previewRect.pivot = new Vector2(0, 1);
                previewRect.anchoredPosition = new Vector2(imageX, -8);
                previewRect.sizeDelta = new Vector2(previewSize, previewSize);
                Image preview = previewObject.GetComponent<Image>();
                preview.raycastTarget = false;
                preview.preserveAspect = true;

                GameObject tierObject = UnityEngine.Object.Instantiate(ToolTip._.text.gameObject, tile, false);
                tierObject.name = "Income and height label " + modelIndex;
                TMP_Text tier = tierObject.GetComponent<TMP_Text>();
                tier.enabled = true;
                List<string> combinationLabels = new List<string>();
                foreach (StyleOption sameModelVariant in sameModelVariants)
                {
                    if (!sameModelVariant.hasEstate) continue;
                    string combination = StyleVariantComboLabel(sameModelVariant, option.previewEstates);
                    if (!combinationLabels.Contains(combination)) combinationLabels.Add(combination);
                }
                tier.text = combinationLabels.Count == 0 ? string.Empty : "(" + string.Join(", ", combinationLabels) + ")";
                tier.color = ColorManager._.lightWhiteSG;
                tier.fontStyle &= ~(FontStyles.UpperCase | FontStyles.SmallCaps);
                tier.fontSize = Mathf.Clamp(previewSize * 0.078125f, 12f, 20f);
                tier.enableAutoSizing = false;
                tier.enableWordWrapping = true;
                tier.overflowMode = TextOverflowModes.Overflow;
                tier.alignment = TextAlignmentOptions.Center;
                tier.raycastTarget = false;
                RectTransform tierRect = tier.rectTransform;
                tierRect.anchorMin = new Vector2(0, 1);
                tierRect.anchorMax = new Vector2(0, 1);
                tierRect.pivot = new Vector2(.5f, 1);
                tierRect.anchoredPosition = new Vector2(centerX, -previewSize - 10);
                tierRect.sizeDelta = new Vector2(previewSize, Mathf.Clamp(tileSize - previewSize - 90f, 22f, 72f));
                LayoutElement tierLayout = tier.GetComponent<LayoutElement>();
                if (tierLayout != null) tierLayout.ignoreLayout = true;
            }

            GameObject labelObject = UnityEngine.Object.Instantiate(ToolTip._.text.gameObject, tile, false);
            labelObject.name = "Style Name";
            TMP_Text label = labelObject.GetComponent<TMP_Text>();
            label.enabled = true;
            label.text = StyleItemLabel(option.label) + "\n" + NormalStyleName(option.group);
            label.color = Color.white;
            label.fontStyle &= ~(FontStyles.UpperCase | FontStyles.SmallCaps);
            label.fontSize = Mathf.Clamp(previewSize * 0.09375f, 12f, 24f);
            label.enableAutoSizing = false;
            label.enableWordWrapping = true;
            label.alignment = TextAlignmentOptions.Center;
            label.overflowMode = TextOverflowModes.Overflow;
            label.raycastTarget = false;
            RectTransform labelRect = label.rectTransform;
            labelRect.anchorMin = new Vector2(0, 0);
            labelRect.anchorMax = new Vector2(1, 0);
            labelRect.pivot = new Vector2(.5f, 0);
            labelRect.offsetMin = new Vector2(4, 2);
            labelRect.offsetMax = new Vector2(-4, tileSize - previewSize - 90);
            LayoutElement labelLayout = label.GetComponent<LayoutElement>();
            if (labelLayout != null) labelLayout.ignoreLayout = true;
            return tile;
        }

        private void HideStyleTooltipPreview(ToolTip tooltip, bool immediate = false)
        {
            if (tooltip == null || !styleTooltipImages.TryGetValue(tooltip, out StyleTooltipPreview state)) return;
            if (state.panel != null) state.panel.gameObject.SetActive(false);
            state.owner = null;
            if (state.nativeStateCaptured)
            {
                if (tooltip.text != null) tooltip.text.enabled = state.nativeTextEnabled;
                if (tooltip.backgroundImage != null) tooltip.backgroundImage.enabled = state.nativeBackgroundEnabled;
                state.nativeStateCaptured = false;
            }
            state.key = null;
        }

        private bool IsPointerInsideStyleTooltipOwner(ToolTip tooltip)
        {
            if (tooltip == null || !styleTooltipImages.TryGetValue(tooltip, out StyleTooltipPreview state) ||
                state.owner == null || !state.owner.isActiveAndEnabled || state.owner.targetRect == null) return false;
            RectTransform target = state.owner.targetRect;
            Canvas canvas = target.GetComponentInParent<Canvas>();
            Camera eventCamera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            return RectTransformUtility.RectangleContainsScreenPoint(target, Input.mousePosition, eventCamera);
        }

        private static StyleOption GetStyleDisplay(Set style, int index)
        {
            string name = string.IsNullOrEmpty(style.name) ? "Style " + (index + 1) : style.name;
            string group = StyleGroup(style, name);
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
            StyleOption display = FindStyleDisplay(styleId);
            if (display != null && ChoiceHasStyle(choice, display.group, display.label)) return true;
            if (!TryGetStyleOptions(lot, out List<StyleOption> options)) return false;
            return options.Exists(option => option.id == styleId && ChoiceHasStyle(choice, option.group, option.label));
        }

        private static bool ApplyChoice(LotUnit lot, string value)
        {
            StyleChoice choice = DecodeChoice(value);
            if (choice == null) return false;
            if (!TryGetStyleOptions(lot, out List<StyleOption> options)) return false;
            options = BuildStyleOptionsWithVariants(lot, options, GetStylePreviewEstates(lot));
            List<StyleOption> candidates = ResolveChoiceOptions(choice, options, lot);
            if (candidates.Count == 0) candidates = GetDefaultStyleOptions(options, lot);
            if (candidates.Count == 0) return false;
            return TryApplyStyle(lot, candidates[UnityEngine.Random.Range(0, candidates.Count)].id);
        }

        private static List<StyleOption> GetDefaultStyleOptions(List<StyleOption> options, LotUnit lot)
        {
            List<StyleOption> result = new List<StyleOption>();
            if (options == null) return result;
            foreach (StyleOption option in options)
            {
                if (option == null || option.isDefault) continue;
                StyleOption variant = lot == null ? option : GetStyleVariant(option, lot.estate, GetLotBuildingHeight(lot));
                if (variant != null) result.Add(variant);
            }
            return result;
        }

        private static string StyleItemLabel(string label)
        {
            if (string.IsNullOrWhiteSpace(label)) return label;
            int slash = label.IndexOf('/');
            return NormalStyleName(slash >= 0 ? label.Substring(slash + 1).Trim() : label.Trim());
        }

        private static string StyleGroup(Set style, string label)
        {
            int slash = string.IsNullOrEmpty(label) ? -1 : label.IndexOf('/');
            if (slash > 0) return NormalizeStyleGroup(NormalStyleName(label.Substring(0, slash).Trim()));
            if (!string.IsNullOrEmpty(style.contentID))
            {
                int idSlash = style.contentID.IndexOf('/');
                string modId = idSlash > 0 ? style.contentID.Substring(0, idSlash) : style.contentID;
                SGMod mod = SGModManager.Mods.Find(candidate => candidate.manifest != null && candidate.manifest.id == modId);
                return NormalizeStyleGroup(NormalStyleName(mod == null ? modId : mod.Title));
            }
            return NormalizeStyleGroup(BuiltInGroupName);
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
            catch (Exception) { }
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

        private static bool UsesSingleFloorSteps(EstateType estate)
        {
            return EstateUtils.FloorsPerBlock(estate, 1) == 1;
        }

        [HarmonyPatch(typeof(EstateUtils), nameof(EstateUtils.GetMinFloorRealForPodium))]
        private static class ShorterSteppedPodiumThresholdPatch
        {
            private static bool Prefix(LotUnit lu, ref int __result)
            {
                if (Instance?.settings?.allowShorterSteppedBuildings != true) return true;
                __result = UsesSingleFloorSteps(lu.estate) ? 3 : 4;
                return false;
            }
        }

        [HarmonyPatch(typeof(EstateUtils), nameof(EstateUtils.GetMinFloorRealForSetback))]
        private static class ShorterSteppedSetbackThresholdPatch
        {
            private static bool Prefix(LotUnit lu, ref int __result)
            {
                if (Instance?.settings?.allowShorterSteppedBuildings != true) return true;
                __result = UsesSingleFloorSteps(lu.estate) ? 5 : 6;
                return false;
            }
        }

        [HarmonyPatch(typeof(EstateUtils), nameof(EstateUtils.GetSetbackCountHeight))]
        private static class ShorterSteppedTopSectionPatch
        {
            private static void Postfix(ref int __result)
            {
                if (Instance?.settings?.allowShorterSteppedBuildings != true) return;
                LotUnit lot = steppedSectionContextLot;
                if (lot == null) return;
                int floors = steppedSectionContextFloors ?? lot.data.floorsReal;
                bool singleFloorSteps = UsesSingleFloorSteps(lot.estate);
                int podiumFloors = singleFloorSteps ? 1 : 2;
                int divisor = singleFloorSteps ? 3 : 6;
                __result = Mathf.Max(1, Mathf.CeilToInt((floors - podiumFloors) / (float)divisor));
            }
        }

        [HarmonyPatch(typeof(LotBuilding), nameof(LotBuilding.BlockDataOf))]
        private static class BlockDataSectionContextPatch
        {
            private static void Prefix(LotUnit lu, out (LotUnit lot, int? floors) __state)
            {
                __state = (steppedSectionContextLot, steppedSectionContextFloors);
                steppedSectionContextLot = lu;
                steppedSectionContextFloors = lu.data.floorsReal;
            }

            private static Exception Finalizer(Exception __exception, (LotUnit lot, int? floors) __state)
            {
                steppedSectionContextLot = __state.lot;
                steppedSectionContextFloors = __state.floors;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(LotBuilding), nameof(LotBuilding.CountInhabitedBlocks), new[]
        {
            typeof(LotUnit), typeof(EstateType), typeof(int), typeof(ValueTuple<int, int, int>)
        })]
        private static class CountBlockSectionContextPatch
        {
            private static void Prefix(LotUnit lu, int floors, out (LotUnit lot, int? floors) __state)
            {
                __state = (steppedSectionContextLot, steppedSectionContextFloors);
                steppedSectionContextLot = lu;
                steppedSectionContextFloors = floors;
            }

            private static Exception Finalizer(Exception __exception, (LotUnit lot, int? floors) __state)
            {
                steppedSectionContextLot = __state.lot;
                steppedSectionContextFloors = __state.floors;
                return __exception;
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

        private sealed class PreviewSunState
        {
            public Sun sun;
            public Camera camera;
            public float cameraFarClip;
            public bool hasCameraFarClip;
            public float hour;
            public object directionalData;
            public PropertyInfo directionalIntensityProperty;
            public float directionalIntensity;
            public bool hasDirectionalIntensity;
            public bool restored;
            public readonly List<PreviewRendererState> renderers = new List<PreviewRendererState>();
        }

        private sealed class PreviewRendererState
        {
            public Renderer renderer;
            public MaterialPropertyBlock propertyBlock;
        }

        [HarmonyPatch]
        private static class PreviewDaylightRenderPatch
        {
            private static readonly FieldInfo StageCameraField = AccessTools.Field(typeof(UIPreviewGenerator), "stageCamera");
            private static readonly FieldInfo StageObjectField = AccessTools.Field(typeof(UIPreviewGenerator), "stageObject");
            private static readonly FieldInfo DirectionalDataField = AccessTools.Field(typeof(Sun), "directionalData");
            private static readonly MethodInfo SunUpdate = AccessTools.Method(typeof(Sun), "Update");
            private static readonly MethodInfo CameraRender = AccessTools.Method(typeof(Camera), nameof(Camera.Render), Type.EmptyTypes);
            private static readonly MethodInfo BeginMethod = AccessTools.Method(typeof(PreviewDaylightRenderPatch), nameof(BeginPreviewRender));
            private static readonly MethodInfo EndMethod = AccessTools.Method(typeof(PreviewDaylightRenderPatch), nameof(EndPreviewRender));
            private static PreviewSunState activeState;
            private static bool hasBuildingColors;
            private static Color primaryBuildingColor;
            private static Color secondaryBuildingColor;
            private static Color roofBuildingColor;
            private static bool backdropSearchDone;
            private static Mesh previewBackdropSphere;
            private static GameObject previewBackdropObject;
            private const float PreviewBackdropRadius = 70f;
            private const float PreviewSunIntensityScale = 0.35f;
            private const float PreviewCameraZoom = 1.5f;
            private const float PreviewCameraElevationDegrees = 8f;
            private const float PreviewCameraTargetRightShift = -0.25f;
            public static void SetBuildingColors(Color primary, Color secondary, Color roof)
            {
                primaryBuildingColor = primary;
                secondaryBuildingColor = secondary;
                roofBuildingColor = roof;
                hasBuildingColors = true;
            }

            public static void ClearBuildingColors()
            {
                hasBuildingColors = false;
            }

            private static MethodBase TargetMethod()
            {
                foreach (Type nested in typeof(UIPreviewGenerator).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
                    if (nested.Name.StartsWith("<CapturePreviewCoroutine>", StringComparison.Ordinal))
                        return AccessTools.Method(nested, "MoveNext");
                return null;
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                foreach (CodeInstruction instruction in instructions)
                {
                    if (CameraRender == null || !instruction.Calls(CameraRender))
                    {
                        yield return instruction;
                        continue;
                    }

                    yield return new CodeInstruction(OpCodes.Dup);
                    yield return new CodeInstruction(OpCodes.Call, BeginMethod);
                    yield return instruction;
                    yield return new CodeInstruction(OpCodes.Call, EndMethod);
                }
            }

            private static void BeginPreviewRender(Camera camera)
            {
                if (activeState != null || camera == null || StageCameraField == null)
                    return;
                UIPreviewGenerator generator = UIPreviewGenerator._;
                if (generator == null ||
                    !ReferenceEquals(StageCameraField.GetValue(generator), camera))
                    return;

                PreviewSunState state = new PreviewSunState();
                state.camera = camera;
                state.cameraFarClip = camera.farClipPlane;
                state.hasCameraFarClip = true;
                activeState = state;
                try
                {
                    if (hasBuildingColors) ReplaceCubeBackdrop(generator, camera);
                    if (hasBuildingColors)
                    {
                        GameObject previewObject = GameObject.Find("Temp_Preview_Mesh");
                        Renderer renderer = previewObject == null ? null : previewObject.GetComponent<Renderer>();
                        if (renderer != null)
                        {
                            Vector3 buildingCenter = renderer.bounds.center;
                            Vector3 cameraOffset = camera.transform.position - buildingCenter;
                            float cameraDistanceBefore = cameraOffset.magnitude;
                            Vector3 horizontalDirection = new Vector3(cameraOffset.x, 0f, cameraOffset.z).normalized;
                            if (horizontalDirection.sqrMagnitude < 0.001f) horizontalDirection = Vector3.back;
                            Vector3 cameraRight = camera.transform.right;
                            Bounds bounds = renderer.bounds;
                            float screenHalfWidth = Mathf.Abs(cameraRight.x) * bounds.extents.x +
                                Mathf.Abs(cameraRight.y) * bounds.extents.y + Mathf.Abs(cameraRight.z) * bounds.extents.z;
                            Vector3 target = buildingCenter + cameraRight * (screenHalfWidth * PreviewCameraTargetRightShift);
                            float cameraDistanceAfter = cameraDistanceBefore / PreviewCameraZoom;
                            float elevation = PreviewCameraElevationDegrees * Mathf.Deg2Rad;
                            Vector3 newOffset = horizontalDirection * (cameraDistanceAfter * Mathf.Cos(elevation)) +
                                Vector3.up * (cameraDistanceAfter * Mathf.Sin(elevation));
                            camera.transform.SetPositionAndRotation(target + newOffset, Quaternion.LookRotation(-newOffset, Vector3.up));
                            MaterialPropertyBlock previous = new MaterialPropertyBlock();
                            renderer.GetPropertyBlock(previous);
                            state.renderers.Add(new PreviewRendererState { renderer = renderer, propertyBlock = previous });
                            MaterialPropertyBlock colors = new MaterialPropertyBlock();
                            colors.SetColor("_BColor", primaryBuildingColor);
                            colors.SetColor("_RColor", secondaryBuildingColor);
                            colors.SetColor("_GColor", roofBuildingColor);
                            renderer.SetPropertyBlock(colors);
                        }
                    }

                    Sun sun = Sun._;
                    if (sun != null && SunUpdate != null)
                    {
                        state.sun = sun;
                        state.hour = sun.hour;
                        state.directionalData = DirectionalDataField == null ? null : DirectionalDataField.GetValue(sun);
                        if (state.directionalData != null)
                        {
                            state.directionalIntensityProperty = AccessTools.Property(state.directionalData.GetType(), "intensity");
                            if (state.directionalIntensityProperty != null && state.directionalIntensityProperty.CanRead &&
                                state.directionalIntensityProperty.GetValue(state.directionalData, null) is float intensity)
                            {
                                state.directionalIntensity = intensity;
                                state.hasDirectionalIntensity = true;
                            }
                        }
                        sun.hour = 12f;
                        SunUpdate.Invoke(sun, null);
                        if (state.hasDirectionalIntensity && state.directionalIntensityProperty.CanWrite)
                            state.directionalIntensityProperty.SetValue(state.directionalData, state.directionalIntensity * PreviewSunIntensityScale, null);
                    }
                }
                catch (Exception)
                {
                    RestoreSun();
                }
            }

            private static void ReplaceCubeBackdrop(UIPreviewGenerator generator, Camera camera)
            {
                if (generator == null) return;
                if (StageObjectField == null)
                {
                    backdropSearchDone = true;
                    return;
                }
                GameObject stage = StageObjectField.GetValue(generator) as GameObject;
                if (stage == null)
                {
                    backdropSearchDone = true;
                    return;
                }

                if (!backdropSearchDone)
                {
                    List<MeshFilter> planes = new List<MeshFilter>();
                    foreach (MeshFilter filter in stage.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (filter == null || filter.sharedMesh == null || filter.gameObject.name.StartsWith("Temp_Preview_", StringComparison.Ordinal))
                            continue;
                        string objectName = filter.gameObject.name;
                        bool namedAxisPlane = string.Equals(objectName, "X_Plane", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(objectName, "Y_Plane", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(objectName, "Z_Plane", StringComparison.OrdinalIgnoreCase);
                        bool genericBackdropPlane = filter.sharedMesh.name.IndexOf("Quad", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            objectName.IndexOf("Plane", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (namedAxisPlane || genericBackdropPlane) planes.Add(filter);
                    }

                    if (planes.Count == 0)
                    {
                        backdropSearchDone = true;
                        return;
                    }

                    MeshRenderer materialSource = null;
                    int disabledPlaneCount = 0;
                    foreach (MeshFilter plane in planes)
                    {
                        MeshRenderer renderer = plane.GetComponent<MeshRenderer>();
                        if (renderer == null) continue;
                        if (materialSource == null && renderer.sharedMaterials != null && renderer.sharedMaterials.Length > 0)
                            materialSource = renderer;
                        renderer.enabled = false;
                        disabledPlaneCount++;
                    }
                    if (disabledPlaneCount == 0)
                    {
                        backdropSearchDone = true;
                        return;
                    }

                    if (previewBackdropSphere == null)
                    {
                        GameObject spherePrimitive = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                        Mesh primitiveMesh = spherePrimitive.GetComponent<MeshFilter>().sharedMesh;
                        previewBackdropSphere = UnityEngine.Object.Instantiate(primitiveMesh);
                        previewBackdropSphere.name = "Keep Style Preview Backdrop Sphere";
                        previewBackdropSphere.hideFlags = HideFlags.HideAndDontSave;
                        int[] triangles = previewBackdropSphere.triangles;
                        for (int i = 0; i + 2 < triangles.Length; i += 3)
                        {
                            int temp = triangles[i + 1];
                            triangles[i + 1] = triangles[i + 2];
                            triangles[i + 2] = temp;
                        }
                        previewBackdropSphere.triangles = triangles;
                        Vector3[] normals = previewBackdropSphere.normals;
                        for (int i = 0; i < normals.Length; i++) normals[i] = -normals[i];
                        previewBackdropSphere.normals = normals;
                        Vector4[] tangents = previewBackdropSphere.tangents;
                        for (int i = 0; i < tangents.Length; i++) tangents[i].w = -tangents[i].w;
                        previewBackdropSphere.tangents = tangents;
                        Collider collider = spherePrimitive.GetComponent<Collider>();
                        if (collider != null) UnityEngine.Object.Destroy(collider);
                        UnityEngine.Object.Destroy(spherePrimitive);
                    }

                    previewBackdropObject = new GameObject("Keep Style Preview Spherical Backdrop");
                    previewBackdropObject.layer = stage.layer;
                    previewBackdropObject.transform.SetParent(stage.transform, false);
                    MeshFilter sphereFilter = previewBackdropObject.AddComponent<MeshFilter>();
                    sphereFilter.sharedMesh = previewBackdropSphere;
                    MeshRenderer sphereRenderer = previewBackdropObject.AddComponent<MeshRenderer>();
                    if (materialSource != null)
                    {
                        sphereRenderer.sharedMaterials = materialSource.sharedMaterials;
                        sphereRenderer.receiveShadows = materialSource.receiveShadows;
                    }
                    sphereRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    backdropSearchDone = true;
                }

                if (previewBackdropObject != null)
                {
                    Vector3 stageScale = stage.transform.lossyScale;
                    previewBackdropObject.transform.localPosition = stage.transform.InverseTransformPoint(generator.spawnPoint);
                    previewBackdropObject.transform.localRotation = Quaternion.identity;
                    previewBackdropObject.transform.localScale = new Vector3(
                        PreviewBackdropRadius * 2f / Mathf.Max(.001f, Mathf.Abs(stageScale.x)),
                        PreviewBackdropRadius * 2f / Mathf.Max(.001f, Mathf.Abs(stageScale.y)),
                        PreviewBackdropRadius * 2f / Mathf.Max(.001f, Mathf.Abs(stageScale.z)));
                    if (camera != null)
                    {
                        float requiredFarClip = PreviewBackdropRadius + Vector3.Distance(camera.transform.position, generator.spawnPoint) + 5f;
                        camera.farClipPlane = Mathf.Max(camera.farClipPlane, requiredFarClip);
                    }
                }
            }

            private static void EndPreviewRender()
            {
                RestoreSun();
            }

            private static Exception Finalizer(Exception __exception)
            {
                RestoreSun();
                return __exception;
            }

            private static void RestoreSun()
            {
                PreviewSunState state = activeState;
                if (state == null || state.restored)
                    return;
                activeState = null;
                state.restored = true;
                if (state.camera != null && state.hasCameraFarClip)
                    state.camera.farClipPlane = state.cameraFarClip;
                for (int i = state.renderers.Count - 1; i >= 0; i--)
                {
                    PreviewRendererState rendererState = state.renderers[i];
                    if (rendererState.renderer != null && rendererState.propertyBlock != null)
                    {
                        try { rendererState.renderer.SetPropertyBlock(rendererState.propertyBlock); }
                        catch (Exception) { }
                    }
                }
                if (state.sun != null && SunUpdate != null)
                {
                    try
                    {
                        state.sun.hour = state.hour;
                        SunUpdate.Invoke(state.sun, null);
                        if (state.hasDirectionalIntensity && state.directionalIntensityProperty != null && state.directionalIntensityProperty.CanWrite)
                            state.directionalIntensityProperty.SetValue(state.directionalData, state.directionalIntensity, null);
                    }
                    catch (Exception) { }
                }
            }
        }

        [HarmonyPatch(typeof(TMP_Dropdown), "Show")]
        private static class PaletteDropdownShowPatch
        {
            private static void Prefix(TMP_Dropdown __instance)
            {
                Instance?.PrepareStylePickerPalettePopup(__instance);
            }

            private static void Postfix(TMP_Dropdown __instance)
            {
                Instance?.PaintStylePickerPalettePopup(__instance);
            }
        }

        [HarmonyPatch(typeof(ToolTip), "ShowGameObjectRawName")]
        private static class StyleTooltipShowPatch
        {
            private static void Postfix(ToolTip __instance, string objectName)
            {
                Instance?.ShowStyleTooltipPreview(__instance, rawText: objectName);
            }
        }

        [HarmonyPatch(typeof(ToolTipTrigger), nameof(ToolTipTrigger.OnPointerEnter))]
        private static class StyleTooltipPointerEnterPatch
        {
            private static void Postfix(ToolTipTrigger __instance)
            {
                if (__instance != null && ToolTip._ != null && Instance != null &&
                    Instance.styleTooltipOptions.ContainsKey(__instance))
                    Instance.ShowStyleTooltipPreview(ToolTip._, __instance);
            }
        }

        [HarmonyPatch(typeof(ToolTipTrigger), nameof(ToolTipTrigger.OnPointerExit))]
        private static class StyleTooltipPointerExitPatch
        {
            private static bool Prefix(ToolTipTrigger __instance)
            {
                if (__instance == null || ToolTip._ == null || Instance == null ||
                    !Instance.styleTooltipOptions.ContainsKey(__instance)) return true;
                RectTransform target = __instance.targetRect;
                Canvas canvas = target == null ? null : target.GetComponentInParent<Canvas>();
                Camera eventCamera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                if (target != null && RectTransformUtility.RectangleContainsScreenPoint(target, Input.mousePosition, eventCamera))
                {
                    return false;
                }
                ToolTipTrigger active = ToolTip._.hovered;
                if (Instance.styleTooltipImages.TryGetValue(ToolTip._, out StyleTooltipPreview state) && state.owner != null)
                    active = state.owner;
                if (active == null || active == __instance)
                    return true;
                return false;
            }
        }

        [HarmonyPatch(typeof(ToolTip), "ShowText")]
        private static class OtherTooltipTextPatch
        {
            private static void Postfix(ToolTip __instance)
            {
                Instance?.ShowStyleTooltipPreview(__instance);
            }
        }

        [HarmonyPatch(typeof(ToolTip), "Show")]
        private static class OtherTooltipLocPatch
        {
            private static void Postfix(ToolTip __instance)
            {
                Instance?.ShowStyleTooltipPreview(__instance);
            }
        }

        [HarmonyPatch(typeof(ToolTip), "ShowCustom")]
        private static class OtherTooltipCustomPatch
        {
            private static void Postfix(ToolTip __instance)
            {
                Instance?.ShowStyleTooltipPreview(__instance);
            }
        }

        [HarmonyPatch(typeof(ToolTip), "Hide")]
        private static class StyleTooltipHidePatch
        {
            private static void Postfix(ToolTip __instance)
            {
                if (Instance == null) return;
                if (Instance.IsPointerInsideStyleTooltipOwner(__instance)) return;
                Instance.HideStyleTooltipPreview(__instance, immediate: true);
            }
        }

        [HarmonyPatch(typeof(ToolTip), "Update")]
        private static class StyleTooltipUpdatePatch
        {
            private static void Postfix(ToolTip __instance)
            {
                Instance?.SyncStyleTooltipOverlay(__instance);
            }
        }

        [HarmonyPatch(typeof(ToolTip), "HideInstant")]
        private static class StyleTooltipHideInstantPatch
        {
            private static void Postfix(ToolTip __instance)
            {
                Instance?.HideStyleTooltipPreview(__instance, immediate: true);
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

        [HarmonyPatch(typeof(Census), "PaletteChanged")]
        private static class CensusPaletteChangedPatch
        {
            private static void Prefix(Census __instance, bool updateMesh)
            {
                if (updateMesh) PreserveCensusPaletteColors(__instance);
            }

            private static void Postfix(Census __instance)
            {
                Instance?.CaptureLotPalette(__instance);
            }
        }

        [HarmonyPatch(typeof(LotDesigner), nameof(LotDesigner.PaletteChanged))]
        private static class ConstructionPaletteChangedPatch
        {
            private static void Postfix(LotDesigner __instance)
            {
                Instance?.CaptureConstructionPalette(__instance);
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
