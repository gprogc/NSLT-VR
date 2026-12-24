// NSLT-VR: VR Options menu injection into the game's pause menu.
// Adds a "VR Options" button to the pause menu that opens an interactive sub-panel
// for live tuning of VR settings via VR controllers and gamepad.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using TMPro;
using BepInEx.Configuration;

namespace NSLTVR
{
    /// <summary>
    /// Manages the VR Options sub-panel and its interactive controls.
    /// </summary>
    internal class VRPauseMenuManager : MonoBehaviour
    {
        private static VRPauseMenuManager _instance;
        internal static VRPauseMenuManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    var go = new GameObject("NSLTVR_VRPauseMenuManager");
                    DontDestroyOnLoad(go);
                    _instance = go.AddComponent<VRPauseMenuManager>();
                }
                return _instance;
            }
        }

        internal UIButton _vrOptionsButton;
        internal bool _panelOpen;
        
        // Native sub-menu buttons (cloned from pause menu template)
        internal List<UIButton> _vrSubmenuButtons = new List<UIButton>();
        private UIButton _worldScaleButton;
        private UIButton _cameraModeButton;
        private UIButton _snapAngleButton;
        private UIButton _desktopViewButton;
        private UIButton _renderScaleButton;
        private UIButton _antiAliasingButton;
        private UIButton _transitionOverlayButton;
        private TextMeshPro _worldScaleLabel;
        private TextMeshPro _cameraModeLabel;
        private TextMeshPro _snapAngleLabel;
        private TextMeshPro _desktopViewLabel;
        private TextMeshPro _renderScaleLabel;
        private TextMeshPro _antiAliasingLabel;
        private TextMeshPro _transitionOverlayLabel;
        
        // World Scale preset values for interactive selector
        private static readonly float[] worldScalePresets = { 1f, 3f, 5f, 8f, 10f, 12f, 15f, 20f, 25f };
        private int _currentWorldScalePresetIndex = 5; // Default to 12x (index 5)
        
        // Camera Mode preset values for interactive selector
        private static readonly YawFollowMode[] cameraModePresets = { YawFollowMode.Snap, YawFollowMode.Smooth };
        private int _currentCameraModePresetIndex = 0; // Default to Snap (index 0)

        // Snap Angle preset values for interactive selector
        private static readonly float[] snapAnglePresets = { 5f, 10f, 15f, 20f, 30f, 45f, 60f, 90f };
        private int _currentSnapAnglePresetIndex = 5; // Default to 45° (index 5)

        // Desktop View preset values for interactive selector
        private static readonly DesktopViewMode[] desktopViewPresets = { DesktopViewMode.Mirror, DesktopViewMode.Spectator };
        private int _currentDesktopViewPresetIndex = 0; // Default to Mirror (index 0)

        // Render Scale preset values for interactive selector
        private static readonly float[] renderScalePresets = { 0.6f, 0.8f, 1.0f, 1.2f, 1.4f, 1.5f };
        private int _currentRenderScalePresetIndex = 1; // Default to 1.0x (index 1)

        // Anti-Aliasing preset values for interactive selector
        private static readonly string[] antiAliasingPresets = { "Off", "FXAA2", "FXAA3Console", "NFAA", "SSAA", "DLAA" };
        private int _currentAntiAliasingPresetIndex = 2; // Default to FXAA3Console (index 2)

        // Transition Overlay preset values for interactive selector
        private static readonly TransitionOverlayMode[] transitionOverlayPresets = { TransitionOverlayMode.None, TransitionOverlayMode.Transparent, TransitionOverlayMode.Opaque };
        private int _currentTransitionOverlayPresetIndex = 0; // Default to None (index 0)
        
        // Original pause menu buttons to restore when closing sub-menu
        internal List<UIButton> _originalPauseMenuButtons = new List<UIButton>();
        
        // Cached references from the pause menu controller for back-button handling
        private object _pauseMenuController;
        private FieldInfo _actionsField;
        private PropertyInfo _backActionProp;
        private PropertyInfo _closeActionProp;
        
        // Controller input state for B button, A button, and stick navigation
        private bool _lastBPressed;
        private bool _lastAPressed;

        // CRITICAL FIX: Suppress native back/cancel action for N frames after closing VR panel
        // This prevents UIPauseMenuController's native B/Back handler from also triggering resume/close
        internal int _suppressBackFrames = 0;

        // CRITICAL FIX: Guard flag to prevent VRPauseMenuLifecycleWatcher.OnDisable from clearing
        // _originalPauseMenuButtons while CloseVRPanel() is actively running.
        private static bool _isClosingPanel;

        // Cached Wwise click sound event names for VR buttons
        internal static string _clickSfxEvent = null;
        internal static string _backSfxEvent = null;
        private static MethodInfo _akPostEventMethod = null;
        private static Type _akSoundEngineType = null;

        /// <summary>
        /// Plays a Wwise UI sound event using AkSoundEngine.PostEvent.
        /// </summary>
        internal static void PlayUISound(string eventName, GameObject targetObj)
        {
            if (string.IsNullOrEmpty(eventName)) return;

            try
            {
                // Cache the AkSoundEngine type and PostEvent method on first call
                if (_akPostEventMethod == null)
                {
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        _akSoundEngineType = assembly.GetType("AkSoundEngine");
                        if (_akSoundEngineType != null)
                        {
                            _akPostEventMethod = _akSoundEngineType.GetMethod("PostEvent", new Type[] { typeof(string), typeof(GameObject) });
                            if (_akPostEventMethod != null)
                            {
                                break;
                            }
                        }
                    }

                    if (_akPostEventMethod == null)
                    {
                        Plugin.Log.LogWarning("[NSLTVR] Could not find AkSoundEngine.PostEvent method");
                        return;
                    }
                }

                // Use targetObj or fallback to active UI GameObject (prefer _vrOptionsButton or pause menu controller)
                GameObject soundTarget = targetObj;
                if (soundTarget == null)
                {
                    // Try to use VR Options button as fallback (has registered AkGameObj)
                    if (_instance != null && _instance._vrOptionsButton != null && _instance._vrOptionsButton.gameObject.activeInHierarchy)
                    {
                        soundTarget = _instance._vrOptionsButton.gameObject;
                    }
                    // Try pause menu controller as second fallback
                    else if (_instance != null && _instance._pauseMenuController != null)
                    {
                        var controllerType = _instance._pauseMenuController.GetType();
                        var gameObjectField = controllerType.GetField("gameObject", BindingFlags.Instance | BindingFlags.Public);
                        if (gameObjectField != null)
                        {
                            soundTarget = gameObjectField.GetValue(_instance._pauseMenuController) as GameObject;
                        }
                    }
                    // Try AudioListener as third fallback (guaranteed to have AkGameObj when paused)
                    else
                    {
                        var listenerType = Type.GetType("UnityEngine.AudioListener, UnityEngine.AudioModule");
                        if (listenerType != null)
                        {
                            var listener = UnityEngine.Object.FindObjectOfType(listenerType);
                            if (listener != null)
                            {
                                soundTarget = ((Component)listener).gameObject;
                            }
                        }
                    }
                    // Final fallback to Camera.main
                    if (soundTarget == null && Camera.main != null)
                    {
                        soundTarget = Camera.main.gameObject;
                    }
                }
                
                if (soundTarget == null)
                {
                    Plugin.Log.LogWarning("[NSLTVR] No target object for sound playback");
                    return;
                }

                _akPostEventMethod.Invoke(null, new object[] { eventName, soundTarget });
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[NSLTVR] Error playing UI sound '" + eventName + "': " + ex.Message);
            }
        }

        // Track when CloseVRPanel was called for OnDisable stack trace logging
        internal static float _lastCloseRealtime = -100f;

        // CRITICAL FIX: Saved NavBackAction GameObject from UIList so we can disable it while
        // the VR sub-panel is open, preventing native Back/Cancel from closing the entire pause book.
        private GameObject _savedNavBackActionGO;

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
        }

        /// <summary>
        /// Injects the VR Options button into the pause menu by cloning Game Options,
        /// inserting it at the correct position in both the visual hierarchy and UIList.ListObjects.
        /// </summary>
        internal void InjectVRButton(object pauseMenuController)
        {
            if (pauseMenuController == null) return;

            // CRITICAL FIX: Reset stale state from previous pause sessions to prevent
            // _panelOpen from blocking VR Options on re-entry after direct unpause (R3 / menu destroy)
            _panelOpen = false;
            _vrSubmenuButtons.Clear();
            _originalPauseMenuButtons.Clear();

            var controllerType = pauseMenuController.GetType();

            // Cache InControl action fields for back-button handling
            _pauseMenuController = pauseMenuController;
            _actionsField = controllerType.GetField("_actions", BindingFlags.Instance | BindingFlags.NonPublic);
            if (_actionsField != null)
            {
                var actionsType = _actionsField.FieldType;
                _backActionProp = actionsType.GetProperty("Back", BindingFlags.Instance | BindingFlags.Public);
                _closeActionProp = actionsType.GetProperty("Close", BindingFlags.Instance | BindingFlags.Public);
            }

            // Find the root menu options array using reflection
            FieldInfo rootMenuOptionsField = controllerType.GetField("_rootMenuOptions", BindingFlags.Instance | BindingFlags.NonPublic);
            if (rootMenuOptionsField == null)
            {
                Plugin.Log.LogWarning("VRPauseMenu: Could not find _rootMenuOptions field");
                return;
            }

            Array rootMenuOptions = rootMenuOptionsField.GetValue(pauseMenuController) as Array;
            if (rootMenuOptions == null || rootMenuOptions.Length == 0)
            {
                Plugin.Log.LogWarning("VRPauseMenu: _rootMenuOptions is null or empty");
                return;
            }

            // Find the UIList field
            FieldInfo uiListField = controllerType.GetField("_myUIList", BindingFlags.Instance | BindingFlags.NonPublic);
            if (uiListField == null)
            {
                Plugin.Log.LogWarning("VRPauseMenu: Could not find _myUIList field");
                return;
            }

            UIList uiList = uiListField.GetValue(pauseMenuController) as UIList;
            if (uiList == null)
            {
                Plugin.Log.LogWarning("VRPauseMenu: _myUIList is null");
                return;
            }

            // Find the list visual root
            FieldInfo listVisualRootField = controllerType.GetField("_myListVisualRoot", BindingFlags.Instance | BindingFlags.NonPublic);
            if (listVisualRootField == null)
            {
                Plugin.Log.LogWarning("VRPauseMenu: Could not find _myListVisualRoot field");
                return;
            }

            GameObject listVisualRoot = listVisualRootField.GetValue(pauseMenuController) as GameObject;
            if (listVisualRoot == null)
            {
                Plugin.Log.LogWarning("VRPauseMenu: _myListVisualRoot is null");
                return;
            }

            // Find the Game Options button specifically (not World Select which may have conditional visibility)
            // RootMenuOption has: _menuButton (UIButton), _menuToShowGameObject, _menuItemUIList
            // We need to find which index corresponds to "Game Options" by checking button labels
            UIButton templateButton = null;
            int gameOptionsIndex = -1;
            var menuButtonProp = rootMenuOptions.GetValue(0).GetType().GetProperty("MenuButton", BindingFlags.Instance | BindingFlags.Public);

            for (int i = 0; i < rootMenuOptions.Length; i++)
            {
                var option = rootMenuOptions.GetValue(i);
                UIButton btn = menuButtonProp.GetValue(option, null) as UIButton;
                if (btn == null) continue;

                // Check the button label text to identify Game Options
                FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
                if (buttonLabelField != null)
                {
                    TextMeshPro label = buttonLabelField.GetValue(btn) as TextMeshPro;
                    if (label != null && label.text != null)
                    {
                        string labelText = label.text.Trim();
                        // Match "Game Options" or localized variants containing "Options"
                        if (labelText.IndexOf("Game Option", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            labelText.IndexOf("Options", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            templateButton = btn;
                            gameOptionsIndex = i;
                            break;
                        }
                    }
                }
            }

            // Fallback: if we couldn't identify Game Options by label, use the second-to-last option
            // (typical order: Resume, World Select, Game Options, Main Menu, Quit)
            if (templateButton == null)
            {
                Plugin.Log.LogWarning("VRPauseMenu: Could not find Game Options by label, falling back to index-based selection");
                for (int i = 0; i < rootMenuOptions.Length; i++)
                {
                    var option = rootMenuOptions.GetValue(i);
                    UIButton btn = menuButtonProp.GetValue(option, null) as UIButton;
                    if (btn != null && btn.gameObject.activeInHierarchy)
                    {
                        // Use the third button (index 2) as Game Options, or last valid one
                        if (i == Math.Min(2, rootMenuOptions.Length - 1))
                        {
                            templateButton = btn;
                            gameOptionsIndex = i;
                            break;
                        }
                    }
                }
            }

            if (templateButton == null)
            {
                Plugin.Log.LogWarning("VRPauseMenu: Could not find any template button");
                return;
            }

            // Clone the Game Options button
            _vrOptionsButton = Instantiate(templateButton, listVisualRoot.transform);
            _vrOptionsButton.name = "VROptionsButton";

            // Cache the SFXOnClick field from the template button for Wwise click sound
            try
            {
                FieldInfo sfxField = typeof(UIButton).GetField("SFXOnClick", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (sfxField != null)
                {
                    _clickSfxEvent = sfxField.GetValue(_vrOptionsButton) as string;
                }
                else
                {
                    Plugin.Log.LogWarning("[NSLTVR] Could not find SFXOnClick field on UIButton");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[NSLTVR] Error reading SFXOnClick: " + ex.Message);
            }

            // Ensure proper transform settings
            RectTransform btnRect = _vrOptionsButton.GetComponent<RectTransform>();
            if (btnRect != null)
            {
                btnRect.localScale = Vector3.one;
                btnRect.localRotation = Quaternion.identity;
            }
            _vrOptionsButton.gameObject.SetActive(true);

            // CRITICAL FIX: Clear the original button's click action/delegate so it doesn't open Game Options menu
            // We still want native click sound/animation, but not the original action
            Button unityBtn = _vrOptionsButton.GetComponent<Button>();
            if (unityBtn != null)
            {
                // Remove all existing onClick listeners (the original Game Options action)
                unityBtn.onClick.RemoveAllListeners();
                
                // Wire Unity Button.onClick as fallback for mouse/controller input
                unityBtn.onClick.AddListener(() => ToggleVRPanel());
            }

            // CRITICAL FIX: Clear any UIButton-specific click delegates/callbacks that might trigger pause menu actions
            // Check for common delegate fields on UIButton (Action, UnityEvent, OnClick delegates)
            var buttonType = typeof(UIButton);
            string[] potentialDelegateFields = new string[] { "onClick", "OnClick", "clickAction", "ClickAction", "_onClick", "_clickAction" };
            foreach (var fieldName in potentialDelegateFields)
            {
                FieldInfo field = buttonType.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field != null)
                {
                    field.SetValue(_vrOptionsButton, null);
                }
            }

            // Also check for any UnityEvent fields that might be wired to pause menu actions
            FieldInfo[] allFields = buttonType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            foreach (var field in allFields)
            {
                if (typeof(UnityEngine.Events.UnityEvent).IsAssignableFrom(field.FieldType))
                {
                    var unityEvent = field.GetValue(_vrOptionsButton) as UnityEngine.Events.UnityEvent;
                    if (unityEvent != null)
                    {
                        unityEvent.RemoveAllListeners();
                    }
                }
            }

            // CRITICAL FIX: Destroy ALL I2.Loc localization components immediately after cloning
            // OnEnable() already fired during Instantiate, so we must Destroy (not just disable)
            var allComponents = _vrOptionsButton.GetComponentsInChildren<Component>(true);
            foreach (var comp in allComponents)
            {
                if (comp != null && comp.GetType().FullName != null && comp.GetType().FullName.StartsWith("I2.Loc"))
                {
                    Destroy(comp);
                }
            }

            // CRITICAL FIX: Remove any click-action components (UIOpenScreenOnClick, UIRResumeOnClick, etc.)
            // while keeping UIButton, VRButtonLabelKeeper, RectTransform, CanvasRenderer, TextMeshPro, Image intact
            // This allows UIButton.OnClick() to execute natively and play SFXOnClick audio on first click
            var clickActionComponents = _vrOptionsButton.GetComponents<MonoBehaviour>();
            foreach (var comp in clickActionComponents)
            {
                if (comp == null) continue;
                
                string typeName = comp.GetType().FullName ?? "";
                
                // Keep these components intact
                if (typeName.Contains("UIButton") ||
                    typeName.Contains("VRButtonLabelKeeper") ||
                    typeName.Contains("RectTransform") ||
                    typeName.Contains("CanvasRenderer") ||
                    typeName.Contains("TextMeshPro") ||
                    typeName.Contains("Image"))
                {
                    continue;
                }
                
                // Remove any click-action components (UIOpenScreenOnClick, UIRResumeOnClick, etc.)
                if (typeName.Contains("OnClick") || typeName.Contains("ClickAction") || typeName.Contains("ButtonAction"))
                {
                    Destroy(comp);
                }
            }

            // Update the button label and guard it in Update()
            FieldInfo buttonLabelField2 = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (buttonLabelField2 != null)
            {
                TextMeshPro label = buttonLabelField2.GetValue(_vrOptionsButton) as TextMeshPro;
                if (label != null)
                {
                    label.text = "VR Options";
                    label.ForceMeshUpdate();
                }
            }
            
            // Also check for any Text components in children and update them
            var textComponents = _vrOptionsButton.GetComponentsInChildren<Text>(true);
            foreach (var txt in textComponents)
            {
                if (txt != null && txt.text.Contains("Game Option"))
                {
                    txt.text = "VR Options";
                }
            }
            
            var tmpComponents = _vrOptionsButton.GetComponentsInChildren<TextMeshPro>(true);
            foreach (var tmp in tmpComponents)
            {
                if (tmp != null && tmp.text.Contains("Game Option"))
                {
                    tmp.text = "VR Options";
                }
            }

            // Set sibling index right after Game Options in the visual hierarchy
            // The template button's transform tells us where to insert
            Transform templateTransform = templateButton.transform;
            int desiredSiblingIndex = templateTransform.GetSiblingIndex() + 1;
            _vrOptionsButton.transform.SetSiblingIndex(desiredSiblingIndex);

            // Insert into UIList.ListObjects at the matching index (after Game Options)
            // This ensures navigation order matches visual order
            List<GameObject> listObjects = uiList.ListObjects;
            int insertIndex = gameOptionsIndex + 1;
            if (insertIndex > listObjects.Count) insertIndex = listObjects.Count;
            listObjects.Insert(insertIndex, _vrOptionsButton.gameObject);

            // Call DoLayout() to reposition all buttons including the new one
            MethodInfo doLayoutMethod = typeof(UIList).GetMethod("DoLayout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (doLayoutMethod != null)
            {
                doLayoutMethod.Invoke(uiList, null);
            }

            // Also force layout rebuild for any Unity UI components
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(listVisualRoot.transform as RectTransform);

            // Attach VRButtonLabelKeeper to enforce "VR Options" label every frame via LateUpdate()
            // This overrides any localization or UIPauseMenuController resets that happen after our Start() Postfix
            VRButtonLabelKeeper labelKeeper = _vrOptionsButton.gameObject.AddComponent<VRButtonLabelKeeper>();

            // Attach VRPauseMenuLifecycleWatcher to reset state when pause menu is disabled/destroyed
            VRPauseMenuLifecycleWatcher lifecycleWatcher = _vrOptionsButton.gameObject.AddComponent<VRPauseMenuLifecycleWatcher>();
        }

        /// <summary>
        /// Toggles the VR Options panel visibility.
        /// </summary>
        internal void ToggleVRPanel()
        {
            if (_panelOpen)
            {
                CloseVRPanel();
            }
            else
            {
                OpenVRPanel();
            }
        }

        /// <summary>
        /// Opens the VR Options sub-menu by cloning native pause menu buttons inside _myUIList.
        /// </summary>
        internal void OpenVRPanel()
        {
            var pauseMenuController = FindObjectOfType<Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController>();
            if (pauseMenuController == null)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: UIPauseMenuController not found, aborting");
                return;
            }

            // Find the UIList field
            FieldInfo uiListField = typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController).GetField("_myUIList", BindingFlags.Instance | BindingFlags.NonPublic);
            if (uiListField == null)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: Could not find _myUIList field");
                return;
            }

            UIList uiList = uiListField.GetValue(pauseMenuController) as UIList;
            if (uiList == null)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: _myUIList is null");
                return;
            }

            // Find the list visual root
            FieldInfo listVisualRootField = typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController).GetField("_myListVisualRoot", BindingFlags.Instance | BindingFlags.NonPublic);
            if (listVisualRootField == null)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: Could not find _myListVisualRoot field");
                return;
            }

            GameObject listVisualRoot = listVisualRootField.GetValue(pauseMenuController) as GameObject;
            if (listVisualRoot == null)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: _myListVisualRoot is null");
                return;
            }

            // CRITICAL FIX: Use _vrOptionsButton.gameObject directly as template (guaranteed to exist since user just clicked it)
            if (_vrOptionsButton == null || !_vrOptionsButton.gameObject.activeInHierarchy)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: _vrOptionsButton is null or inactive, cannot use as template");
                return;
            }

            // CRITICAL FIX: Save and disable UIList's NavBackAction GameObject so native Back/Cancel
            // does not close the entire pause book while our VR sub-panel is open.
            try
            {
                FieldInfo navBackActionField = typeof(UIList).GetField("NavBackAction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (navBackActionField != null)
                {
                    _savedNavBackActionGO = navBackActionField.GetValue(uiList) as GameObject;
                    if (_savedNavBackActionGO != null)
                    {
                        _savedNavBackActionGO.SetActive(false);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[NSLTVR] OpenVRPanel: Could not disable NavBackAction: " + ex.Message);
            }

            // Store original pause menu buttons so we can restore them later
            _originalPauseMenuButtons.Clear();
            List<GameObject> listObjects = uiList.ListObjects;
            
            // Deactivate all current root UIList items (including "VR Options") and save them
            foreach (GameObject go in listObjects)
            {
                UIButton btn = go.GetComponent<UIButton>();
                if (btn != null)
                {
                    _originalPauseMenuButtons.Add(btn);
                    
                    // CRITICAL FIX: Deselect/unhighlight the button before deactivating it
                    // Try common UIButton deselect methods to clear any lingering highlight
                    MethodInfo deselectMethod = typeof(UIButton).GetMethod("OnDeselect", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (deselectMethod != null)
                    {
                        deselectMethod.Invoke(btn, null);
                    }
                    
                    // Also try setting Selected property to false if it exists
                    PropertyInfo selectedProp = typeof(UIButton).GetProperty("Selected", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (selectedProp != null && selectedProp.CanWrite)
                    {
                        selectedProp.SetValue(btn, false, null);
                    }
                    
                    // Also try Unhighlight method
                    MethodInfo unhighlightMethod = typeof(UIButton).GetMethod("Unhighlight", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (unhighlightMethod != null)
                    {
                        unhighlightMethod.Invoke(btn, null);
                    }
                    
                    btn.gameObject.SetActive(false);
                }
            }
            
            // Clear UIList.ListObjects so only our 1 new button appears
            listObjects.Clear();

            // CRITICAL FIX: Copy _vrSubmenuButtons to a temporary array and clear the list BEFORE
            // destroying/deactivating those GameObjects. Never modify a List<> inside a foreach loop.
            var toDestroy = _vrSubmenuButtons.ToArray();
            _vrSubmenuButtons.Clear();
            foreach (UIButton btn in toDestroy)
            {
                if (btn != null) Destroy(btn.gameObject);
            }

            // Create World Scale button by cloning _vrOptionsButton.gameObject
            UIButton worldScaleBtn = Instantiate(_vrOptionsButton, listVisualRoot.transform);
            worldScaleBtn.name = "VRWorldScaleButton";
            worldScaleBtn.gameObject.SetActive(true);
            
            // Clear I2.Loc components and onClick listeners
            var allComponents = worldScaleBtn.GetComponentsInChildren<Component>(true);
            foreach (var comp in allComponents)
            {
                if (comp != null && comp.GetType().FullName != null && comp.GetType().FullName.StartsWith("I2.Loc"))
                {
                    Destroy(comp);
                }
            }
            
            // CRITICAL FIX: Remove or update VRButtonLabelKeeper on cloned button to prevent overwriting label
            var labelKeepers = worldScaleBtn.GetComponents<VRButtonLabelKeeper>();
            foreach (var keeper in labelKeepers)
            {
                Destroy(keeper);
            }
            
            Button unityBtn = worldScaleBtn.GetComponent<Button>();
            if (unityBtn != null)
            {
                unityBtn.onClick.RemoveAllListeners();
                unityBtn.onClick.AddListener(() => CycleWorldScale());
            }

            // Update label to show current World Scale value with visual bar
            FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (buttonLabelField != null)
            {
                _worldScaleLabel = buttonLabelField.GetValue(worldScaleBtn) as TextMeshPro;
                if (_worldScaleLabel != null)
                {
                    UpdateWorldScaleLabel();
                    _worldScaleLabel.ForceMeshUpdate();
                }
            }

            // Add VRButtonLabelKeeper with custom target label for World Scale
            VRButtonLabelKeeper worldScaleKeeper = worldScaleBtn.gameObject.AddComponent<VRButtonLabelKeeper>();
            worldScaleKeeper.TargetLabel = FormatWorldScaleLabel(Plugin.WorldScale.Value);

            // Insert into UIList
            listObjects.Add(worldScaleBtn.gameObject);
            _vrSubmenuButtons.Add(worldScaleBtn);
            _worldScaleButton = worldScaleBtn;

            // Create Camera Mode button by cloning _vrOptionsButton.gameObject
            UIButton cameraModeBtn = Instantiate(_vrOptionsButton, listVisualRoot.transform);
            cameraModeBtn.name = "VRCameraModeButton";
            cameraModeBtn.gameObject.SetActive(true);
            
            // Clear I2.Loc components and onClick listeners
            var allComponents2 = cameraModeBtn.GetComponentsInChildren<Component>(true);
            foreach (var comp in allComponents2)
            {
                if (comp != null && comp.GetType().FullName != null && comp.GetType().FullName.StartsWith("I2.Loc"))
                {
                    Destroy(comp);
                }
            }
            
            // CRITICAL FIX: Remove or update VRButtonLabelKeeper on cloned button to prevent overwriting label
            var labelKeepers2 = cameraModeBtn.GetComponents<VRButtonLabelKeeper>();
            foreach (var keeper in labelKeepers2)
            {
                Destroy(keeper);
            }
            
            Button unityBtn2 = cameraModeBtn.GetComponent<Button>();
            if (unityBtn2 != null)
            {
                unityBtn2.onClick.RemoveAllListeners();
                unityBtn2.onClick.AddListener(() => CycleCameraMode());
            }

            // Update label to show current Camera Mode value
            FieldInfo buttonLabelField2 = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (buttonLabelField2 != null)
            {
                _cameraModeLabel = buttonLabelField2.GetValue(cameraModeBtn) as TextMeshPro;
                if (_cameraModeLabel != null)
                {
                    _cameraModeLabel.text = FormatCameraModeLabel(Plugin.YawMode.Value);
                    _cameraModeLabel.ForceMeshUpdate();
                }
            }

            // Add VRButtonLabelKeeper with custom target label for Camera Mode
            VRButtonLabelKeeper cameraModeKeeper = cameraModeBtn.gameObject.AddComponent<VRButtonLabelKeeper>();
            cameraModeKeeper.TargetLabel = FormatCameraModeLabel(Plugin.YawMode.Value);

            // Insert into UIList (after World Scale button)
            listObjects.Add(cameraModeBtn.gameObject);
            _vrSubmenuButtons.Add(cameraModeBtn);
            _cameraModeButton = cameraModeBtn;

            // Create Snap Angle button by cloning _vrOptionsButton.gameObject
            UIButton snapAngleBtn = Instantiate(_vrOptionsButton, listVisualRoot.transform);
            snapAngleBtn.name = "VRSnapAngleButton";
            snapAngleBtn.gameObject.SetActive(true);
            
            // Clear I2.Loc components and onClick listeners
            var allComponents3 = snapAngleBtn.GetComponentsInChildren<Component>(true);
            foreach (var comp in allComponents3)
            {
                if (comp != null && comp.GetType().FullName != null && comp.GetType().FullName.StartsWith("I2.Loc"))
                {
                    Destroy(comp);
                }
            }
            
            // CRITICAL FIX: Remove or update VRButtonLabelKeeper on cloned button to prevent overwriting label
            var labelKeepers3 = snapAngleBtn.GetComponents<VRButtonLabelKeeper>();
            foreach (var keeper in labelKeepers3)
            {
                Destroy(keeper);
            }
            
            Button unityBtn3 = snapAngleBtn.GetComponent<Button>();
            if (unityBtn3 != null)
            {
                unityBtn3.onClick.RemoveAllListeners();
                unityBtn3.onClick.AddListener(() => CycleSnapAngle());
            }

            // Update label to show current Snap Angle value
            FieldInfo buttonLabelField3 = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (buttonLabelField3 != null)
            {
                _snapAngleLabel = buttonLabelField3.GetValue(snapAngleBtn) as TextMeshPro;
                if (_snapAngleLabel != null)
                {
                    _snapAngleLabel.text = FormatSnapAngleLabel(Plugin.SnapAngle.Value);
                    _snapAngleLabel.ForceMeshUpdate();
                }
            }

            // Add VRButtonLabelKeeper with custom target label for Snap Angle
            VRButtonLabelKeeper snapAngleKeeper = snapAngleBtn.gameObject.AddComponent<VRButtonLabelKeeper>();
            snapAngleKeeper.TargetLabel = FormatSnapAngleLabel(Plugin.SnapAngle.Value);

            // Insert into UIList (after Camera Mode button)
            listObjects.Add(snapAngleBtn.gameObject);
            _vrSubmenuButtons.Add(snapAngleBtn);
            _snapAngleButton = snapAngleBtn;

            // Create Desktop View button by cloning _vrOptionsButton.gameObject
            UIButton desktopViewBtn = Instantiate(_vrOptionsButton, listVisualRoot.transform);
            desktopViewBtn.name = "VRDesktopViewButton";
            desktopViewBtn.gameObject.SetActive(true);
            
            // Clear I2.Loc components and onClick listeners
            var allComponents4 = desktopViewBtn.GetComponentsInChildren<Component>(true);
            foreach (var comp in allComponents4)
            {
                if (comp != null && comp.GetType().FullName != null && comp.GetType().FullName.StartsWith("I2.Loc"))
                {
                    Destroy(comp);
                }
            }
            
            // CRITICAL FIX: Remove or update VRButtonLabelKeeper on cloned button to prevent overwriting label
            var labelKeepers4 = desktopViewBtn.GetComponents<VRButtonLabelKeeper>();
            foreach (var keeper in labelKeepers4)
            {
                Destroy(keeper);
            }
            
            Button unityBtn4 = desktopViewBtn.GetComponent<Button>();
            if (unityBtn4 != null)
            {
                unityBtn4.onClick.RemoveAllListeners();
                unityBtn4.onClick.AddListener(() => CycleDesktopView());
            }

            // Update label to show current Desktop View value
            FieldInfo buttonLabelField4 = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (buttonLabelField4 != null)
            {
                _desktopViewLabel = buttonLabelField4.GetValue(desktopViewBtn) as TextMeshPro;
                if (_desktopViewLabel != null)
                {
                    _desktopViewLabel.text = FormatDesktopViewLabel(Plugin.DesktopView.Value);
                    _desktopViewLabel.ForceMeshUpdate();
                }
            }

            // Add VRButtonLabelKeeper with custom target label for Desktop View
            VRButtonLabelKeeper desktopViewKeeper = desktopViewBtn.gameObject.AddComponent<VRButtonLabelKeeper>();
            desktopViewKeeper.TargetLabel = FormatDesktopViewLabel(Plugin.DesktopView.Value);

            // Insert into UIList (after Snap Angle button)
            listObjects.Add(desktopViewBtn.gameObject);
            _vrSubmenuButtons.Add(desktopViewBtn);
            _desktopViewButton = desktopViewBtn;

            // Create Render Scale button by cloning _vrOptionsButton.gameObject
            UIButton renderScaleBtn = Instantiate(_vrOptionsButton, listVisualRoot.transform);
            renderScaleBtn.name = "VRRenderScaleButton";
            renderScaleBtn.gameObject.SetActive(true);
            
            // Clear I2.Loc components and onClick listeners
            var allComponents5 = renderScaleBtn.GetComponentsInChildren<Component>(true);
            foreach (var comp in allComponents5)
            {
                if (comp != null && comp.GetType().FullName != null && comp.GetType().FullName.StartsWith("I2.Loc"))
                {
                    Destroy(comp);
                }
            }
            
            // CRITICAL FIX: Remove or update VRButtonLabelKeeper on cloned button to prevent overwriting label
            var labelKeepers5 = renderScaleBtn.GetComponents<VRButtonLabelKeeper>();
            foreach (var keeper in labelKeepers5)
            {
                Destroy(keeper);
            }
            
            Button unityBtn5 = renderScaleBtn.GetComponent<Button>();
            if (unityBtn5 != null)
            {
                unityBtn5.onClick.RemoveAllListeners();
                unityBtn5.onClick.AddListener(() => CycleRenderScale());
            }

            // Update label to show current Render Scale value
            FieldInfo buttonLabelField5 = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (buttonLabelField5 != null)
            {
                _renderScaleLabel = buttonLabelField5.GetValue(renderScaleBtn) as TextMeshPro;
                if (_renderScaleLabel != null)
                {
                    _renderScaleLabel.text = FormatRenderScaleLabel(Plugin.EyeResolutionScale.Value);
                    _renderScaleLabel.ForceMeshUpdate();
                }
            }

            // Add VRButtonLabelKeeper with custom target label for Render Scale
            VRButtonLabelKeeper renderScaleKeeper = renderScaleBtn.gameObject.AddComponent<VRButtonLabelKeeper>();
            renderScaleKeeper.TargetLabel = FormatRenderScaleLabel(Plugin.EyeResolutionScale.Value);

            // Insert into UIList (after Desktop View button)
            listObjects.Add(renderScaleBtn.gameObject);
            _vrSubmenuButtons.Add(renderScaleBtn);
            _renderScaleButton = renderScaleBtn;

            // Create Anti-Aliasing button by cloning _vrOptionsButton.gameObject
            UIButton antiAliasingBtn = Instantiate(_vrOptionsButton, listVisualRoot.transform);
            antiAliasingBtn.name = "VRAntiAliasingButton";
            antiAliasingBtn.gameObject.SetActive(true);
            
            // Clear I2.Loc components and onClick listeners
            var allComponents7 = antiAliasingBtn.GetComponentsInChildren<Component>(true);
            foreach (var comp in allComponents7)
            {
                if (comp != null && comp.GetType().FullName != null && comp.GetType().FullName.StartsWith("I2.Loc"))
                {
                    Destroy(comp);
                }
            }
            
            // CRITICAL FIX: Remove or update VRButtonLabelKeeper on cloned button to prevent overwriting label
            var labelKeepers7 = antiAliasingBtn.GetComponents<VRButtonLabelKeeper>();
            foreach (var keeper in labelKeepers7)
            {
                Destroy(keeper);
            }
            
            Button unityBtn7 = antiAliasingBtn.GetComponent<Button>();
            if (unityBtn7 != null)
            {
                unityBtn7.onClick.RemoveAllListeners();
                unityBtn7.onClick.AddListener(() => CycleAntiAliasing());
            }

            // Update label to show current Anti-Aliasing value
            FieldInfo buttonLabelField7 = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (buttonLabelField7 != null)
            {
                _antiAliasingLabel = buttonLabelField7.GetValue(antiAliasingBtn) as TextMeshPro;
                if (_antiAliasingLabel != null)
                {
                    _antiAliasingLabel.text = FormatAntiAliasingLabel(Plugin.EyeAntiAliasing.Value);
                    _antiAliasingLabel.ForceMeshUpdate();
                }
            }

            // Add VRButtonLabelKeeper with custom target label for Anti-Aliasing
            VRButtonLabelKeeper antiAliasingKeeper = antiAliasingBtn.gameObject.AddComponent<VRButtonLabelKeeper>();
            antiAliasingKeeper.TargetLabel = FormatAntiAliasingLabel(Plugin.EyeAntiAliasing.Value);

            // Insert into UIList
            listObjects.Add(antiAliasingBtn.gameObject);
            _vrSubmenuButtons.Add(antiAliasingBtn);
            _antiAliasingButton = antiAliasingBtn;

            // Create Transition Overlay button by cloning _vrOptionsButton.gameObject
            UIButton transitionOverlayBtn = Instantiate(_vrOptionsButton, listVisualRoot.transform);
            transitionOverlayBtn.name = "VRTransitionOverlayButton";
            transitionOverlayBtn.gameObject.SetActive(true);
            
            // Clear I2.Loc components and onClick listeners
            var allComponents8 = transitionOverlayBtn.GetComponentsInChildren<Component>(true);
            foreach (var comp in allComponents8)
            {
                if (comp != null && comp.GetType().FullName != null && comp.GetType().FullName.StartsWith("I2.Loc"))
                {
                    Destroy(comp);
                }
            }
            
            // CRITICAL FIX: Remove or update VRButtonLabelKeeper on cloned button to prevent overwriting label
            var labelKeepers8 = transitionOverlayBtn.GetComponents<VRButtonLabelKeeper>();
            foreach (var keeper in labelKeepers8)
            {
                Destroy(keeper);
            }
            
            Button unityBtn8 = transitionOverlayBtn.GetComponent<Button>();
            if (unityBtn8 != null)
            {
                unityBtn8.onClick.RemoveAllListeners();
                unityBtn8.onClick.AddListener(() => CycleTransitionOverlay());
            }

            // Update label to show current Transition Overlay value
            FieldInfo buttonLabelField8 = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (buttonLabelField8 != null)
            {
                _transitionOverlayLabel = buttonLabelField8.GetValue(transitionOverlayBtn) as TextMeshPro;
                if (_transitionOverlayLabel != null)
                {
                    _transitionOverlayLabel.text = FormatTransitionOverlayLabel(Plugin.TransitionOverlay.Value);
                    _transitionOverlayLabel.ForceMeshUpdate();
                }
            }

            // Add VRButtonLabelKeeper with custom target label for Transition Overlay
            VRButtonLabelKeeper transitionOverlayKeeper = transitionOverlayBtn.gameObject.AddComponent<VRButtonLabelKeeper>();
            transitionOverlayKeeper.TargetLabel = FormatTransitionOverlayLabel(Plugin.TransitionOverlay.Value);

            // Insert into UIList (after Anti-Aliasing button)
            listObjects.Add(transitionOverlayBtn.gameObject);
            _vrSubmenuButtons.Add(transitionOverlayBtn);
            _transitionOverlayButton = transitionOverlayBtn;

            // Call DoLayout() to reposition all buttons
            MethodInfo doLayoutMethod = typeof(UIList).GetMethod("DoLayout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (doLayoutMethod != null)
            {
                doLayoutMethod.Invoke(uiList, null);
            }

            // Force layout rebuild
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(listVisualRoot.transform as RectTransform);

            _panelOpen = true;

            Type uiListType = uiList.GetType();
            // CRITICAL FIX: Reset UIList's internal selection index to 0 so World Scale is highlighted first
            // Try multiple possible field names for the selection index (including base types)
            string[] selectedIndexFieldNames = new string[] { "SelectedIndex", "CurrentIndex", "_selectedIndex", "_currentIndex", "m_SelectedIndex", "selectedIndex", "currentIndex" };
            bool indexReset = false;
            
            foreach (string fieldName in selectedIndexFieldNames)
            {
                // Check fields on UIList and all base types
                FieldInfo selectedIndexField = uiListType.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (selectedIndexField != null && selectedIndexField.FieldType == typeof(int))
                {
                    selectedIndexField.SetValue(uiList, 0);
                    indexReset = true;
                    break;
                }
                
                // Check properties on UIList and all base types
                PropertyInfo selectedIndexProp = uiListType.GetProperty(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (selectedIndexProp != null && selectedIndexProp.PropertyType == typeof(int) && selectedIndexProp.CanWrite)
                {
                    selectedIndexProp.SetValue(uiList, 0, null);
                    indexReset = true;
                    break;
                }
            }
            
            // If no exact match, try any int field/property with "index", "select", "focus", or "current" in the name
            if (!indexReset)
            {
                FieldInfo[] allFields = uiListType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (var field in allFields)
                {
                    string lowerName = field.Name.ToLowerInvariant();
                    if ((lowerName.Contains("index") || lowerName.Contains("select") || lowerName.Contains("focus") || lowerName.Contains("current")) &&
                        field.FieldType == typeof(int))
                    {
                        field.SetValue(uiList, 0);
                        indexReset = true;
                        break;
                    }
                }
                
                if (!indexReset)
                {
                    PropertyInfo[] allProps = uiListType.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    foreach (var prop in allProps)
                    {
                        string lowerName = prop.Name.ToLowerInvariant();
                        if ((lowerName.Contains("index") || lowerName.Contains("select") || lowerName.Contains("focus") || lowerName.Contains("current")) &&
                            prop.PropertyType == typeof(int) && prop.CanWrite)
                        {
                            prop.SetValue(uiList, 0, null);
                            indexReset = true;
                            break;
                        }
                    }
                }
            }
            
            // Try calling any Select/Highlight/Focus method with 0 or the first button
            if (!indexReset && _vrSubmenuButtons.Count > 0)
            {
                MethodInfo[] allMethods = uiListType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (var method in allMethods)
                {
                    string lowerName = method.Name.ToLowerInvariant();
                    if (lowerName.Contains("select") || lowerName.Contains("highlight") || lowerName.Contains("focus"))
                    {
                        ParameterInfo[] parameters = method.GetParameters();
                        try
                        {
                            if (parameters.Length == 0)
                            {
                                method.Invoke(uiList, null);
                                indexReset = true;
                                break;
                            }
                            else if (parameters.Length == 1)
                            {
                                Type paramType = parameters[0].ParameterType;
                                if (paramType == typeof(int))
                                {
                                    method.Invoke(uiList, new object[] { 0 });
                                    indexReset = true;
                                    break;
                                }
                                else if (paramType == typeof(UIButton) || paramType == typeof(GameObject) || paramType == typeof(MonoBehaviour))
                                {
                                    object arg = _vrSubmenuButtons[0] as MonoBehaviour;
                                    if (arg == null) arg = _vrSubmenuButtons[0].gameObject;
                                    method.Invoke(uiList, new object[] { arg });
                                    indexReset = true;
                                    break;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Plugin.Log.LogWarning("[NSLTVR] OpenVRPanel: Error calling UIList." + method.Name + ": " + ex.Message);
                        }
                    }
                }
            }
            
            if (!indexReset)
            {
                Plugin.Log.LogWarning("[NSLTVR] OpenVRPanel: Could not find any selection index field/property/method on UIList");
            }

            // CRITICAL FIX: Select and highlight the World Scale button (index 0)
            if (_worldScaleButton != null && EventSystem.current != null)
            {
                // Set EventSystem focus to the World Scale button
                EventSystem.current.SetSelectedGameObject(_worldScaleButton.gameObject);
                
                // Also call UIButton's select/highlight method if available
                MethodInfo selectMethod = typeof(UIButton).GetMethod("OnSelect", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (selectMethod != null)
                {
                    selectMethod.Invoke(_worldScaleButton, null);
                }
                
                // Also try setting Selected property to true
                PropertyInfo selectedProp = typeof(UIButton).GetProperty("Selected", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (selectedProp != null && selectedProp.CanWrite)
                {
                    selectedProp.SetValue(_worldScaleButton, true, null);
                }
                
                // Also try SetHighlighted method if it exists
                MethodInfo setHighlightedMethod = typeof(UIButton).GetMethod("SetHighlighted", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (setHighlightedMethod != null)
                {
                    setHighlightedMethod.Invoke(_worldScaleButton, new object[] { true });
                }
            }
        }

        /// <summary>
        /// Closes the VR Options sub-menu and restores original pause menu buttons.
        /// </summary>
        internal void CloseVRPanel()
        {
            if (!_panelOpen) return;

            // Record the time when panel was closed for OnDisable stack trace logging
            _lastCloseRealtime = Time.realtimeSinceStartup;

            // CRITICAL FIX: Set guard flag so VRPauseMenuLifecycleWatcher.OnDisable does NOT clear
            // _originalPauseMenuButtons while we are actively restoring them.
            _isClosingPanel = true;

            try
            {
                // Cache the back button's SFXOnClick event for Wwise click sound when closing
                if (_backSfxEvent == null)
                {
                    var pauseMenuControllerForBack = FindObjectOfType<Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController>();
                    if (pauseMenuControllerForBack != null)
                    {
                        FieldInfo uiListField = typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController).GetField("_myUIList", BindingFlags.Instance | BindingFlags.NonPublic);
                        if (uiListField != null)
                        {
                            UIList uiList = uiListField.GetValue(pauseMenuControllerForBack) as UIList;
                            if (uiList != null)
                            {
                                // Try to find NavBackAction button and cache its SFXOnClick
                                PropertyInfo navBackProp = typeof(UIList).GetProperty("NavBackAction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                                if (navBackProp != null)
                                {
                                    UIButton backButton = navBackProp.GetValue(uiList, null) as UIButton;
                                    if (backButton != null)
                                    {
                                        FieldInfo sfxField = typeof(UIButton).GetField("SFXOnClick", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                                        if (sfxField != null)
                                        {
                                            _backSfxEvent = sfxField.GetValue(backButton) as string;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                // Play the back button click sound when closing VR Options sub-menu
                PlayUISound(_backSfxEvent ?? _clickSfxEvent, null);

                // Save config changes
                Plugin.Instance.Config.Save();

                var pauseMenuController = FindObjectOfType<Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController>();
                if (pauseMenuController != null)
                {
                    // Find the UIList field
                    FieldInfo uiListField = typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController).GetField("_myUIList", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (uiListField != null)
                    {
                        UIList uiList = uiListField.GetValue(pauseMenuController) as UIList;
                        if (uiList != null)
                        {
                            // CRITICAL FIX: Copy _vrSubmenuButtons to a temporary array and clear the list BEFORE
                            // destroying/deactivating those GameObjects. Never modify a List<> inside a foreach loop.
                            var toDestroy = _vrSubmenuButtons.ToArray();
                            _vrSubmenuButtons.Clear();
                            foreach (UIButton btn in toDestroy)
                            {
                                if (btn != null)
                                {
                                    btn.gameObject.SetActive(false);
                                    Destroy(btn.gameObject);
                                }
                            }

                            // CRITICAL FIX: Copy _originalPauseMenuButtons to a temporary list so we never
                            // modify the source list while iterating. Then rebuild uiList.ListObjects.
                            var buttonsToRestore = new List<UIButton>(_originalPauseMenuButtons);
                            List<GameObject> listObjects = uiList.ListObjects;
                            listObjects.Clear();
                            
                            foreach (UIButton btn in buttonsToRestore)
                            {
                                if (btn != null)
                                {
                                    btn.gameObject.SetActive(true);
                                    listObjects.Add(btn.gameObject);
                                }
                            }

                            // Call DoLayout() to reposition all buttons
                            MethodInfo doLayoutMethod = typeof(UIList).GetMethod("DoLayout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            if (doLayoutMethod != null)
                            {
                                doLayoutMethod.Invoke(uiList, null);
                            }

                            // CRITICAL FIX: Reset UIList selection index to VR Options button (index 2) and highlight it.
                            // Use the exact UIList methods confirmed in the log: SelectionIndex, SetSelection, RefreshHighlight.
                            try
                            {
                                PropertyInfo selectionIndexProp = typeof(UIList).GetProperty("SelectionIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                                if (selectionIndexProp != null && selectionIndexProp.CanWrite)
                                {
                                    selectionIndexProp.SetValue(uiList, 2, null);
                                }

                                MethodInfo setSelectionMethod = typeof(UIList).GetMethod("SetSelection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                                if (setSelectionMethod != null)
                                {
                                    ParameterInfo[] sp = setSelectionMethod.GetParameters();
                                    if (sp.Length == 1 && sp[0].ParameterType == typeof(int))
                                    {
                                        setSelectionMethod.Invoke(uiList, new object[] { 2 });
                                    }
                                }

                                MethodInfo refreshHighlightMethod = typeof(UIList).GetMethod("RefreshHighlight", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                                if (refreshHighlightMethod != null)
                                {
                                    refreshHighlightMethod.Invoke(uiList, null);
                                }
                            }
                            catch (Exception ex)
                            {
                                Plugin.Log.LogWarning("[NSLTVR] CloseVRPanel: Error setting selection/highlight: " + ex.Message);
                            }

                            // CRITICAL FIX: Do NOT re-enable NavBackAction here - let DecrementSuppressBackFrames handle it
                            // after _suppressBackFrames expires and B button is released.
                            // This prevents the pause book from closing immediately when pressing B in VR Options.

                            // Force layout rebuild
                            FieldInfo listVisualRootField = typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController).GetField("_myListVisualRoot", BindingFlags.Instance | BindingFlags.NonPublic);
                            if (listVisualRootField != null)
                            {
                                GameObject listVisualRoot = listVisualRootField.GetValue(pauseMenuController) as GameObject;
                                if (listVisualRoot != null)
                                {
                                    Canvas.ForceUpdateCanvases();
                                    LayoutRebuilder.ForceRebuildLayoutImmediate(listVisualRoot.transform as RectTransform);
                                }
                            }
                        }
                    }
                }

                _panelOpen = false;

                // CRITICAL FIX: Set suppress back frames to prevent native B/Back handler from also triggering resume/close
                _suppressBackFrames = 6;

                // Return focus to VR Options button and re-select it in the UIList
                if (_vrOptionsButton != null && EventSystem.current != null)
                {
                    EventSystem.current.SetSelectedGameObject(_vrOptionsButton.gameObject);
                    
                    // Also call UIButton's select/highlight method if available
                    MethodInfo selectMethod = typeof(UIButton).GetMethod("OnSelect", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (selectMethod != null)
                    {
                        selectMethod.Invoke(_vrOptionsButton, null);
                    }
                    
                    // Also try setting Selected property to true
                    PropertyInfo selectedProp = typeof(UIButton).GetProperty("Selected", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (selectedProp != null && selectedProp.CanWrite)
                    {
                        selectedProp.SetValue(_vrOptionsButton, true, null);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[NSLTVR] CloseVRPanel failed: " + ex);
                // Ensure state is reset even on failure
                _panelOpen = false;
                _suppressBackFrames = 6;
            }
            finally
            {
                // CRITICAL FIX: Always clear the guard flag so future OnDisable calls can clean up normally.
                _isClosingPanel = false;
            }
        }

        /// <summary>
        /// Decrements the suppress back frames counter. Called from Update().
        /// </summary>
        internal void DecrementSuppressBackFrames()
        {
            if (_suppressBackFrames > 0)
            {
                _suppressBackFrames--;
            }
            
            // CRITICAL FIX: Only re-enable NavBackAction when suppress frames expired AND B button is not held down.
            // This prevents the pause book from closing immediately after pressing B in VR Options.
            if (!_panelOpen && _suppressBackFrames <= 0)
            {
                bool bButtonHeld = VRControllers.Right.B;
                if (!bButtonHeld && _savedNavBackActionGO != null)
                {
                    _savedNavBackActionGO.SetActive(true);
                    _savedNavBackActionGO = null;
                }
            }
        }

        /// <summary>
        /// Cycles the World Scale value forward through presets and updates the label.
        /// </summary>
        private void CycleWorldScale()
        {
            // Find current preset index or default to nearest
            float current = Plugin.WorldScale.Value;
            int closestIndex = 0;
            float minDiff = float.MaxValue;
            for (int i = 0; i < worldScalePresets.Length; i++)
            {
                float diff = Mathf.Abs(worldScalePresets[i] - current);
                if (diff < minDiff)
                {
                    minDiff = diff;
                    closestIndex = i;
                }
            }
            
            // Move to next preset (wrap around)
            _currentWorldScalePresetIndex = (closestIndex + 1) % worldScalePresets.Length;
            float newValue = worldScalePresets[_currentWorldScalePresetIndex];
            
            Plugin.WorldScale.Value = newValue;
            
            // Update the label immediately - both VRButtonLabelKeeper and TextMeshPro
            string newLabel = FormatWorldScaleLabel(newValue);
            
            // Update VRButtonLabelKeeper target
            if (_worldScaleButton != null)
            {
                var keeper = _worldScaleButton.GetComponent<VRButtonLabelKeeper>();
                if (keeper != null)
                {
                    keeper.TargetLabel = newLabel;
                }
                
                // Also update the TextMeshPro component directly for immediate visual feedback
                FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
                if (buttonLabelField != null)
                {
                    TextMeshPro label = buttonLabelField.GetValue(_worldScaleButton) as TextMeshPro;
                    if (label != null)
                    {
                        label.text = newLabel;
                        label.ForceMeshUpdate();
                    }
                }
                
                // Also check for any Text components in children
                var textComponents = _worldScaleButton.GetComponentsInChildren<Text>(true);
                foreach (var txt in textComponents)
                {
                    if (txt != null && txt.text.Contains("World Scale"))
                    {
                        txt.text = newLabel;
                    }
                }
            }
            
            OnVRSettingChanged("World Scale", newValue);
        }

        /// <summary>
        /// Cycles the Camera Mode value forward through presets and updates the label.
        /// </summary>
        internal void CycleCameraMode()
        {
            // Find current preset index or default to nearest
            YawFollowMode current = Plugin.YawMode.Value;
            int closestIndex = 0;
            for (int i = 0; i < cameraModePresets.Length; i++)
            {
                if (cameraModePresets[i] == current)
                {
                    closestIndex = i;
                    break;
                }
            }
            
            // Move to next preset (wrap around)
            _currentCameraModePresetIndex = (closestIndex + 1) % cameraModePresets.Length;
            YawFollowMode newValue = cameraModePresets[_currentCameraModePresetIndex];
            
            Plugin.YawMode.Value = newValue;
            
            // Update the label immediately - both VRButtonLabelKeeper and TextMeshPro
            string newLabel = FormatCameraModeLabel(newValue);
            
            // Update VRButtonLabelKeeper target
            if (_cameraModeButton != null)
            {
                var keeper = _cameraModeButton.GetComponent<VRButtonLabelKeeper>();
                if (keeper != null)
                {
                    keeper.TargetLabel = newLabel;
                }
                
                // Also update the TextMeshPro component directly for immediate visual feedback
                FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
                if (buttonLabelField != null)
                {
                    TextMeshPro label = buttonLabelField.GetValue(_cameraModeButton) as TextMeshPro;
                    if (label != null)
                    {
                        label.text = newLabel;
                        label.ForceMeshUpdate();
                    }
                }
                
                // Also check for any Text components in children
                var textComponents = _cameraModeButton.GetComponentsInChildren<Text>(true);
                foreach (var txt in textComponents)
                {
                    if (txt != null && txt.text.Contains("Camera Mode"))
                    {
                        txt.text = newLabel;
                    }
                }
            }
            
            OnVRSettingChanged("Camera Mode", newValue.ToString());
        }

        /// <summary>
        /// Cycles the Snap Angle value forward through presets and updates the label.
        /// </summary>
        internal void CycleSnapAngle()
        {
            // Find current preset index or default to nearest
            float current = Plugin.SnapAngle.Value;
            int closestIndex = 0;
            float minDiff = float.MaxValue;
            for (int i = 0; i < snapAnglePresets.Length; i++)
            {
                float diff = Mathf.Abs(snapAnglePresets[i] - current);
                if (diff < minDiff)
                {
                    minDiff = diff;
                    closestIndex = i;
                }
            }
            
            // Move to next preset (wrap around)
            _currentSnapAnglePresetIndex = (closestIndex + 1) % snapAnglePresets.Length;
            float newValue = snapAnglePresets[_currentSnapAnglePresetIndex];
            
            Plugin.SnapAngle.Value = newValue;
            
            // Update the label immediately - both VRButtonLabelKeeper and TextMeshPro
            string newLabel = FormatSnapAngleLabel(newValue);
            
            // Update VRButtonLabelKeeper target
            if (_snapAngleButton != null)
            {
                var keeper = _snapAngleButton.GetComponent<VRButtonLabelKeeper>();
                if (keeper != null)
                {
                    keeper.TargetLabel = newLabel;
                }
                
                // Also update the TextMeshPro component directly for immediate visual feedback
                FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
                if (buttonLabelField != null)
                {
                    TextMeshPro label = buttonLabelField.GetValue(_snapAngleButton) as TextMeshPro;
                    if (label != null)
                    {
                        label.text = newLabel;
                        label.ForceMeshUpdate();
                    }
                }
                
                // Also check for any Text components in children
                var textComponents = _snapAngleButton.GetComponentsInChildren<Text>(true);
                foreach (var txt in textComponents)
                {
                    if (txt != null && txt.text.Contains("Snap Angle"))
                    {
                        txt.text = newLabel;
                    }
                }
            }
            
            OnVRSettingChanged("Snap Angle", newValue.ToString());
        }

        /// <summary>
        /// Cycles the Desktop View value forward through presets and updates the label.
        /// </summary>
        internal void CycleDesktopView()
        {
            // Find current preset index or default to nearest
            DesktopViewMode current = Plugin.DesktopView.Value;
            int closestIndex = 0;
            for (int i = 0; i < desktopViewPresets.Length; i++)
            {
                if (desktopViewPresets[i] == current)
                {
                    closestIndex = i;
                    break;
                }
            }
            
            // Move to next preset (wrap around)
            _currentDesktopViewPresetIndex = (closestIndex + 1) % desktopViewPresets.Length;
            DesktopViewMode newValue = desktopViewPresets[_currentDesktopViewPresetIndex];
            
            Plugin.DesktopView.Value = newValue;
            
            // Update the label immediately - both VRButtonLabelKeeper and TextMeshPro
            string newLabel = FormatDesktopViewLabel(newValue);
            
            // Update VRButtonLabelKeeper target
            if (_desktopViewButton != null)
            {
                var keeper = _desktopViewButton.GetComponent<VRButtonLabelKeeper>();
                if (keeper != null)
                {
                    keeper.TargetLabel = newLabel;
                }
                
                // Also update the TextMeshPro component directly for immediate visual feedback
                FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
                if (buttonLabelField != null)
                {
                    TextMeshPro label = buttonLabelField.GetValue(_desktopViewButton) as TextMeshPro;
                    if (label != null)
                    {
                        label.text = newLabel;
                        label.ForceMeshUpdate();
                    }
                }
                
                // Also check for any Text components in children
                var textComponents = _desktopViewButton.GetComponentsInChildren<Text>(true);
                foreach (var txt in textComponents)
                {
                    if (txt != null && txt.text.Contains("Desktop View"))
                    {
                        txt.text = newLabel;
                    }
                }
            }
            
            OnVRSettingChanged("Desktop View", newValue.ToString());
        }

        /// <summary>
        /// Cycles the Render Scale value forward through presets and updates the label.
        /// </summary>
        internal void CycleRenderScale()
        {
            // Find current preset index or default to nearest
            float current = Plugin.EyeResolutionScale.Value;
            int closestIndex = 0;
            float minDiff = float.MaxValue;
            for (int i = 0; i < renderScalePresets.Length; i++)
            {
                float diff = Mathf.Abs(renderScalePresets[i] - current);
                if (diff < minDiff)
                {
                    minDiff = diff;
                    closestIndex = i;
                }
            }
            
            // Move to next preset (wrap around)
            _currentRenderScalePresetIndex = (closestIndex + 1) % renderScalePresets.Length;
            float newValue = renderScalePresets[_currentRenderScalePresetIndex];
            
            Plugin.EyeResolutionScale.Value = newValue;
            
            // Update the label immediately - both VRButtonLabelKeeper and TextMeshPro
            string newLabel = FormatRenderScaleLabel(newValue);
            
            // Update VRButtonLabelKeeper target
            if (_renderScaleButton != null)
            {
                var keeper = _renderScaleButton.GetComponent<VRButtonLabelKeeper>();
                if (keeper != null)
                {
                    keeper.TargetLabel = newLabel;
                }
                
                // Also update the TextMeshPro component directly for immediate visual feedback
                FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
                if (buttonLabelField != null)
                {
                    TextMeshPro label = buttonLabelField.GetValue(_renderScaleButton) as TextMeshPro;
                    if (label != null)
                    {
                        label.text = newLabel;
                        label.ForceMeshUpdate();
                    }
                }
                
                // Also check for any Text components in children
                var textComponents = _renderScaleButton.GetComponentsInChildren<Text>(true);
                foreach (var txt in textComponents)
                {
                    if (txt != null && txt.text.Contains("Render Scale"))
                    {
                        txt.text = newLabel;
                    }
                }
            }
            
            OnVRSettingChanged("Render Scale", newValue.ToString());
        }

        /// <summary>
        /// Cycles the Anti-Aliasing value forward through presets and updates the label.
        /// </summary>
        internal void CycleAntiAliasing()
        {
            // Find current preset index or default to nearest (case-insensitive match)
            string current = Plugin.EyeAntiAliasing.Value;
            int closestIndex = 2; // Default to FXAA3Console if unrecognized
            for (int i = 0; i < antiAliasingPresets.Length; i++)
            {
                if (string.Equals(antiAliasingPresets[i], current, StringComparison.OrdinalIgnoreCase))
                {
                    closestIndex = i;
                    break;
                }
            }
            
            // Move to next preset (wrap around)
            _currentAntiAliasingPresetIndex = (closestIndex + 1) % antiAliasingPresets.Length;
            string newValue = antiAliasingPresets[_currentAntiAliasingPresetIndex];
            
            Plugin.EyeAntiAliasing.Value = newValue;
            
            // Update the label immediately - both VRButtonLabelKeeper and TextMeshPro
            string newLabel = FormatAntiAliasingLabel(newValue);
            
            // Update VRButtonLabelKeeper target
            if (_antiAliasingButton != null)
            {
                var keeper = _antiAliasingButton.GetComponent<VRButtonLabelKeeper>();
                if (keeper != null)
                {
                    keeper.TargetLabel = newLabel;
                }
                
                // Also update the TextMeshPro component directly for immediate visual feedback
                FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
                if (buttonLabelField != null)
                {
                    TextMeshPro label = buttonLabelField.GetValue(_antiAliasingButton) as TextMeshPro;
                    if (label != null)
                    {
                        label.text = newLabel;
                        label.ForceMeshUpdate();
                    }
                }
                
                // Also check for any Text components in children
                var textComponents = _antiAliasingButton.GetComponentsInChildren<Text>(true);
                foreach (var txt in textComponents)
                {
                    if (txt != null && txt.text.Contains("Anti-Aliasing"))
                    {
                        txt.text = newLabel;
                    }
                }
            }
            
            OnVRSettingChanged("Anti-Aliasing", newValue);
        }

        /// <summary>
        /// Cycles the Transition Overlay value forward through presets and updates the label.
        /// </summary>
        internal void CycleTransitionOverlay()
        {
            // Find current preset index or default to nearest
            TransitionOverlayMode current = Plugin.TransitionOverlay.Value;
            int closestIndex = 0;
            for (int i = 0; i < transitionOverlayPresets.Length; i++)
            {
                if (transitionOverlayPresets[i] == current)
                {
                    closestIndex = i;
                    break;
                }
            }
            
            // Move to next preset (wrap around)
            _currentTransitionOverlayPresetIndex = (closestIndex + 1) % transitionOverlayPresets.Length;
            TransitionOverlayMode newValue = transitionOverlayPresets[_currentTransitionOverlayPresetIndex];
            
            Plugin.TransitionOverlay.Value = newValue;
            
            // Update the label immediately - both VRButtonLabelKeeper and TextMeshPro
            string newLabel = FormatTransitionOverlayLabel(newValue);
            
            // Update VRButtonLabelKeeper target
            if (_transitionOverlayButton != null)
            {
                var keeper = _transitionOverlayButton.GetComponent<VRButtonLabelKeeper>();
                if (keeper != null)
                {
                    keeper.TargetLabel = newLabel;
                }
                
                // Also update the TextMeshPro component directly for immediate visual feedback
                FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
                if (buttonLabelField != null)
                {
                    TextMeshPro label = buttonLabelField.GetValue(_transitionOverlayButton) as TextMeshPro;
                    if (label != null)
                    {
                        label.text = newLabel;
                        label.ForceMeshUpdate();
                    }
                }
                
                // Also check for any Text components in children
                var textComponents = _transitionOverlayButton.GetComponentsInChildren<Text>(true);
                foreach (var txt in textComponents)
                {
                    if (txt != null && txt.text.Contains("Transition Overlay"))
                    {
                        txt.text = newLabel;
                    }
                }
            }
            
            OnVRSettingChanged("Transition Overlay", newValue.ToString());
        }

        /// <summary>
        /// Increases the World Scale value through presets and updates the label.
        /// </summary>
        internal void IncrementWorldScale()
        {
            // Find current preset index or default to nearest
            float current = Plugin.WorldScale.Value;
            int closestIndex = 0;
            float minDiff = float.MaxValue;
            for (int i = 0; i < worldScalePresets.Length; i++)
            {
                float diff = Mathf.Abs(worldScalePresets[i] - current);
                if (diff < minDiff)
                {
                    minDiff = diff;
                    closestIndex = i;
                }
            }
            
            // Move to next preset (wrap around)
            _currentWorldScalePresetIndex = (closestIndex + 1) % worldScalePresets.Length;
            float newValue = worldScalePresets[_currentWorldScalePresetIndex];
            
            Plugin.WorldScale.Value = newValue;
            
            // CRITICAL: Update VRButtonLabelKeeper's TargetLabel immediately so LateUpdate() doesn't overwrite it
            string newLabel = FormatWorldScaleLabel(newValue);
            if (_vrSubmenuButtons != null && _vrSubmenuButtons.Count > 0)
            {
                UIButton worldScaleBtn = _vrSubmenuButtons[0];
                if (worldScaleBtn != null)
                {
                    var keeper = worldScaleBtn.GetComponent<VRButtonLabelKeeper>();
                    if (keeper != null)
                    {
                        keeper.TargetLabel = newLabel;
                    }
                    
                    // Also directly update all Text/TMP_Text components in the button hierarchy
                    Component[] allComponents = worldScaleBtn.GetComponentsInChildren<Component>(true);
                    foreach (Component comp in allComponents)
                    {
                        if (comp == null) continue;
                        
                        // Try UnityEngine.UI.Text
                        Text textComp = comp as Text;
                        if (textComp != null)
                        {
                            textComp.text = newLabel;
                        }
                        
                        // Try TMPro.TextMeshProUGUI
                        TMPro.TextMeshProUGUI tmpComp = comp as TMPro.TextMeshProUGUI;
                        if (tmpComp != null)
                        {
                            tmpComp.text = newLabel;
                            tmpComp.ForceMeshUpdate();
                        }
                        
                        // Try TMPro.TextMeshPro (legacy)
                        TMPro.TextMeshPro tmpLegacy = comp as TMPro.TextMeshPro;
                        if (tmpLegacy != null)
                        {
                            tmpLegacy.text = newLabel;
                            tmpLegacy.ForceMeshUpdate();
                        }
                    }
                }
            }
            
            UpdateWorldScaleLabel();
            OnVRSettingChanged("World Scale", newValue);
        }

        /// <summary>
        /// Formats the World Scale value.
        /// Example: "World Scale: 1", "World Scale: 1/3", "World Scale: 1/12"
        /// </summary>
        private string FormatWorldScaleLabel(float scale)
        {
            // If scale is 1, show as "1"
            if (scale == 1f)
            {
                return "World Scale: 1";
            }
            
            // For values > 1, show as fraction (1/Nx where N is the scale value)
            int denominator = Mathf.RoundToInt(scale);
            return "World Scale: 1/" + denominator;
        }

        /// <summary>
        /// Formats the Camera Mode label for display on the button.
        /// </summary>
        private string FormatCameraModeLabel(YawFollowMode mode)
        {
            switch (mode)
            {
                case YawFollowMode.Snap:
                    return "Camera Mode: Snap";
                case YawFollowMode.Smooth:
                    return "Camera Mode: Smooth";
                case YawFollowMode.Fixed:
                    return "Camera Mode: Fixed";
                default:
                    return "Camera Mode: Snap";
            }
        }

        /// <summary>
        /// Formats the Snap Angle label for display on the button.
        /// </summary>
        private string FormatSnapAngleLabel(float angle)
        {
            return string.Format("Snap Angle: {0}°", Mathf.RoundToInt(angle));
        }

        /// <summary>
        /// Formats the Desktop View label for display on the button.
        /// </summary>
        private string FormatDesktopViewLabel(DesktopViewMode mode)
        {
            switch (mode)
            {
                case DesktopViewMode.Mirror:
                    return "Desktop View: Mirror";
                case DesktopViewMode.Spectator:
                    return "Desktop View: Spectator";
                default:
                    return "Desktop View: Mirror";
            }
        }

        /// <summary>
        /// Formats the Render Scale label for display on the button.
        /// Example: "Render Scale: < 1x >", "Render Scale: < 1.2x >"
        /// </summary>
        private string FormatRenderScaleLabel(float scale)
        {
            return "Render Scale: " + scale.ToString("0.##") + "x";
        }

        /// <summary>
        /// Formats the Anti-Aliasing label for display on the button.
        /// Example: "Anti-Aliasing: FXAA3Console"
        /// </summary>
        private string FormatAntiAliasingLabel(string mode)
        {
            return "Anti-Aliasing: " + mode;
        }

        /// <summary>
        /// Formats the Transition Overlay label for display on the button.
        /// Example: "Transition Overlay: None", "Transition Overlay: Transparent", "Transition Overlay: Opaque"
        /// </summary>
        private string FormatTransitionOverlayLabel(TransitionOverlayMode mode)
        {
            switch (mode)
            {
                case TransitionOverlayMode.None:
                    return "Transition Overlay: None";
                case TransitionOverlayMode.Transparent:
                    return "Transition Overlay: Transparent";
                case TransitionOverlayMode.Opaque:
                    return "Transition Overlay: Opaque";
                default:
                    return "Transition Overlay: None";
            }
        }

        /// <summary>
        /// Updates the World Scale button label with current value and visual bar.
        /// </summary>
        private void UpdateWorldScaleLabel()
        {
            if (_worldScaleLabel != null)
            {
                _worldScaleLabel.text = FormatWorldScaleLabel(Plugin.WorldScale.Value);
                _worldScaleLabel.ForceMeshUpdate();
                
                // Also update the VRButtonLabelKeeper's target label
                if (_worldScaleButton != null)
                {
                    var keeper = _worldScaleButton.GetComponent<VRButtonLabelKeeper>();
                    if (keeper != null)
                    {
                        keeper.TargetLabel = FormatWorldScaleLabel(Plugin.WorldScale.Value);
                    }
                }
            }
        }

        /// <summary>
        /// Handles controller input for VR Options sub-menu (B button, stick left/right, A button).
        /// Called from Update() postfix on UIPauseMenuController.
        /// </summary>
        internal void HandleVRSubmenuInput()
        {
            if (!_panelOpen) return;

            // Check for B button press (right controller) - close sub-menu
            bool bPressed = VRControllers.Right.B;
            if (bPressed && !_lastBPressed)
            {
                CloseVRPanel();
                return;
            }
            _lastBPressed = bPressed;

            // Check for A button press - cycle World Scale or activate Back button
            bool aPressed = VRControllers.Right.A;
            if (aPressed && !_lastAPressed)
            {
                // Determine which button is currently selected in UIList
                int selectedIndex = GetUIListSelectedIndex();
                
                if (selectedIndex == 0 && _worldScaleButton != null)
                {
                    // World Scale button selected - cycle forward through presets
                    CycleWorldScale();
                    
                    // Play native click sound if available
                    PlayButtonClickSound(_worldScaleButton);
                }
            }
            _lastAPressed = aPressed;

            // Right stick Left/Right is intentionally disabled in the sub-menu.
            // Use A button to cycle World Scale presets instead.
        }

        /// <summary>
        /// Gets the currently selected index in UIList via reflection.
        /// </summary>
        private int GetUIListSelectedIndex()
        {
            var pauseMenuController = FindObjectOfType<Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController>();
            if (pauseMenuController == null) return -1;

            FieldInfo uiListField = typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController).GetField("_myUIList", BindingFlags.Instance | BindingFlags.NonPublic);
            if (uiListField == null) return -1;

            UIList uiList = uiListField.GetValue(pauseMenuController) as UIList;
            if (uiList == null) return -1;

            // Try to get SelectedIndex or CurrentIndex
            FieldInfo selectedIndexField = typeof(UIList).GetField("SelectedIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (selectedIndexField != null)
            {
                object value = selectedIndexField.GetValue(uiList);
                if (value is int) return (int)value;
            }

            FieldInfo currentIndexField = typeof(UIList).GetField("CurrentIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (currentIndexField != null)
            {
                object value = currentIndexField.GetValue(uiList);
                if (value is int) return (int)value;
            }

            return -1;
        }

        /// <summary>
        /// Plays the native button click sound for a UIButton.
        /// </summary>
        private void PlayButtonClickSound(UIButton button)
        {
            if (button == null) return;

            MethodInfo playSoundMethod = typeof(UIButton).GetMethod("PlayClickSound", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (playSoundMethod != null)
            {
                playSoundMethod.Invoke(button, null);
            }
        }

        /// <summary>
        /// Recenter the VR view.
        /// </summary>
        private void RecenterVR()
        {
            OwnVR ownVR = FindObjectOfType<OwnVR>();
            if (ownVR != null)
            {
                // Call the Recenter method via reflection since it's private
                MethodInfo recenterMethod = typeof(OwnVR).GetMethod("Recenter", BindingFlags.Instance | BindingFlags.NonPublic);
                if (recenterMethod != null)
                {
                    recenterMethod.Invoke(ownVR, null);
                }
            }
        }

        /// <summary>
        /// Handle VR setting changes that require immediate updates.
        /// </summary>
        private void OnVRSettingChanged(string settingName, object newValue)
        {
        }

        /// <summary>
        /// Guards the VR Options button label to prevent it from being reset to "Game Options".
        /// Called every frame from UIPauseMenuController.Update() postfix.
        /// </summary>
        internal void GuardVRButtonLabel()
        {
            if (_vrOptionsButton == null) return;

            // Check the main button label - unconditionally enforce "VR Options"
            FieldInfo buttonLabelField = typeof(UIButton).GetField("_buttonLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            if (buttonLabelField != null)
            {
                TextMeshPro label = buttonLabelField.GetValue(_vrOptionsButton) as TextMeshPro;
                if (label != null && label.text != "VR Options")
                {
                    label.text = "VR Options";
                    label.ForceMeshUpdate();
                }
            }

            // Also check for any Text components that might have been reset - unconditionally enforce
            var textComponents = _vrOptionsButton.GetComponentsInChildren<Text>(true);
            foreach (var txt in textComponents)
            {
                if (txt != null && txt.text != "VR Options")
                {
                    txt.text = "VR Options";
                }
            }

            var tmpComponents = _vrOptionsButton.GetComponentsInChildren<TextMeshPro>(true);
            foreach (var tmp in tmpComponents)
            {
                if (tmp != null && tmp.text != "VR Options")
                {
                    tmp.text = "VR Options";
                }
            }
        }

        /// <summary>
        /// MonoBehaviour attached to the cloned VR Options button that enforces the label text
        /// every frame via LateUpdate(), overriding any localization or UIPauseMenuController resets.
        /// Uses reflection to find all text components (TMP_Text, Text, custom Playful classes)
        /// so it works regardless of the exact text component type used by the game.
        /// </summary>
        internal class VRButtonLabelKeeper : MonoBehaviour
        {
            public string TargetLabel = "VR Options";

            private void OnEnable()
            {
                EnforceLabel();
            }

            private void LateUpdate()
            {
                EnforceLabel();
            }

            private void EnforceLabel()
            {
                // Find all components that have a "text" property (TMP_Text, Text, custom classes)
                Component[] allComponents = GetComponentsInChildren<Component>(true);
                foreach (Component comp in allComponents)
                {
                    if (comp == null) continue;

                    // Use reflection to find any component with a settable "text" property
                    PropertyInfo textProp = comp.GetType().GetProperty("text", BindingFlags.Instance | BindingFlags.Public);
                    if (textProp != null && textProp.CanWrite)
                    {
                        object currentValue = textProp.GetValue(comp, null);
                        string currentText = currentValue as string;

                        // Only enforce on components that currently have non-null text
                        // and aren't already set to our target label
                        if (currentText != null && currentText != TargetLabel)
                        {
                            // Check if this looks like a button label (contains "Option" or similar)
                            // to avoid accidentally changing unrelated text fields
                            if (currentText.IndexOf("Option", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                currentText.IndexOf("Game", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                currentText.IndexOf("World Scale", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                currentText.IndexOf("Camera Mode", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                currentText.IndexOf("Snap Angle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                currentText.IndexOf("Desktop View", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                currentText.IndexOf("Render Scale", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                currentText.IndexOf("Anti-Aliasing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                currentText.IndexOf("Transition Overlay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                currentText.IndexOf("Back", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                // Only assign if text is actually different to prevent mesh rebuilds/jitter
                                if (textProp.GetValue(comp, null) as string != TargetLabel)
                                {
                                    textProp.SetValue(comp, TargetLabel, null);

                                    // Force mesh update for TextMeshPro components
                                    MethodInfo forceMeshUpdate = comp.GetType().GetMethod("ForceMeshUpdate", BindingFlags.Instance | BindingFlags.Public);
                                    if (forceMeshUpdate != null)
                                    {
                                        forceMeshUpdate.Invoke(comp, null);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Lightweight MonoBehaviour helper that resets VRPauseMenuManager state when the pause menu
        /// is disabled or destroyed. This replaces invalid Harmony patches on Unity lifecycle methods.
        /// </summary>
        internal class VRPauseMenuLifecycleWatcher : MonoBehaviour
        {
            private void OnDisable()
            {
                // CRITICAL FIX: Do NOT clear _originalPauseMenuButtons while CloseVRPanel() is actively running.
                if (_isClosingPanel) return;

                VRPauseMenuManager manager = VRPauseMenuManager.Instance;
                if (manager != null && manager._panelOpen)
                {
                    manager._panelOpen = false;
                    manager._vrSubmenuButtons.Clear();
                    // CRITICAL FIX: Do NOT clear _originalPauseMenuButtons here - only clear in InjectVRButton()
                }
            }

            private void OnDestroy()
            {
                // CRITICAL FIX: Do NOT clear _originalPauseMenuButtons while CloseVRPanel() is actively running.
                if (_isClosingPanel) return;

                VRPauseMenuManager manager = VRPauseMenuManager.Instance;
                if (manager != null && manager._panelOpen)
                {
                    manager._panelOpen = false;
                    manager._vrSubmenuButtons.Clear();
                    // CRITICAL FIX: Do NOT clear _originalPauseMenuButtons here - only clear in InjectVRButton()
                }
            }
        }
    }

    /// <summary>
    /// Harmony patch to inject VR Options button into the pause menu.
    /// Patches after UIPauseMenuController.Start so all root menu options are initialized.
    /// </summary>
    [HarmonyPatch(typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController), "Start")]
    internal static class Patch_UIPauseMenuController_Start
    {
        private static void Postfix(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController __instance)
        {
            try
            {
                VRPauseMenuManager.Instance.InjectVRButton(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("VRPauseMenu: Failed to inject VR button: " + e.Message + "\n" + e.StackTrace);
            }
        }
    }

    /// <summary>
    /// Harmony prefix patch on UIPauseMenuController.OnRootMenuButtonSelected to intercept clicks
    /// on our cloned VR Options button and open the VR panel instead of UIGameplayOptionsMenu.
    /// We use a prefix so we can return false and prevent the original method from running,
    /// which would otherwise close the pause screen or unpause the game.
    /// CRITICAL: Also blocks when any VR Options sub-menu button is clicked to prevent native Game Options from opening.
    /// </summary>
    [HarmonyPatch(typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController), "OnRootMenuButtonSelected")]
    internal static class Patch_UIPauseMenuController_OnRootMenuButtonSelected
    {
        private static bool Prefix(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController __instance, UIClickEvent e)
        {
            try
            {
                VRPauseMenuManager manager = VRPauseMenuManager.Instance;
                
                // Block OnRootMenuButtonSelected during VR sub-menu / suppress frames unless Right.StickClick is pressed
                if (manager != null && (manager._panelOpen || manager._suppressBackFrames > 0) && !VRControllers.Right.StickClick)
                {
                    return false;
                }
                
                if (manager == null || manager._vrOptionsButton == null) return true;

                GameObject targetGO = e.Target;
                if (targetGO == null) return true;

                // CRITICAL FIX: Block ALL clicks on our VR Options button AND any sub-menu buttons
                // This prevents the native Game Options sub-menu from opening underneath our VR panel
                UIButton clickedButton = targetGO.GetComponent<UIButton>();
                
                // Check if this is our VR Options button or any of its sub-menu clones
                bool isVRButton = (targetGO == manager._vrOptionsButton.gameObject);
                if (!isVRButton && manager._panelOpen)
                {
                    // Check if this button is one of our VR sub-menu buttons (World Scale or Back)
                    foreach (UIButton subBtn in manager._vrSubmenuButtons)
                    {
                        if (subBtn != null && targetGO == subBtn.gameObject)
                        {
                            isVRButton = true;
                            break;
                        }
                    }
                }

                if (isVRButton)
                {
                    // Play native click sound/feedback if available
                    if (clickedButton != null)
                    {
                        MethodInfo playSoundMethod = typeof(UIButton).GetMethod("PlayClickSound", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        if (playSoundMethod != null)
                        {
                            playSoundMethod.Invoke(clickedButton, null);
                        }
                    }
                    
                    // Only toggle panel if this is the main VR Options button (not sub-menu buttons)
                    // Sub-menu buttons have their own onClick handlers wired in OpenVRPanel()
                    if (targetGO == manager._vrOptionsButton.gameObject && !manager._panelOpen)
                    {
                        manager.OpenVRPanel();
                    }
                    
                    return false; // Prevent original method from running (which would open native Game Options)
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("VRPauseMenu: Error in OnRootMenuButtonSelected prefix: " + ex.Message);
            }
            
            return true; // Allow original method to run for other buttons
        }
    }

    /// <summary>
    /// Harmony prefix patch on UIButton.OnClick to intercept clicks on our cloned VR Options button.
    /// This is necessary because UIPauseMenuController.Start() registers OnRootMenuButtonSelected
    /// only on the original buttons before our Start() Postfix runs, so our cloned button never
    /// gets registered. UIButton.OnClick executes every time (plays shake animation and sound),
    /// so we patch it directly to call ToggleVRPanel() instead.
    /// We use a prefix so we can return false and prevent the original method from running,
    /// which would otherwise trigger the native pause menu action.
    /// CRITICAL: Also blocks sub-menu buttons (World Scale, Back) to prevent native actions.
    /// </summary>
    [HarmonyPatch(typeof(UIButton), "OnClick")]
    internal static class Patch_UIButton_OnClick
    {
        private static bool Prefix(UIButton __instance)
        {
            try
            {
                VRPauseMenuManager manager = VRPauseMenuManager.Instance;
                
                // Check if this is the World Scale button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRWorldScaleButton")
                {
                    manager.IncrementWorldScale();
                    return true; // Allow native UIButton.OnClick() to play SFXOnClick
                }
                
                // Check if this is the Camera Mode button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRCameraModeButton")
                {
                    manager.CycleCameraMode();
                    return true; // Allow native UIButton.OnClick() to play SFXOnClick
                }
                
                // Check if this is the Snap Angle button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRSnapAngleButton")
                {
                    manager.CycleSnapAngle();
                    return true; // Allow native UIButton.OnClick() to play SFXOnClick
                }
                
                // Check if this is the Desktop View button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRDesktopViewButton")
                {
                    manager.CycleDesktopView();
                    return true; // Allow native UIButton.OnClick() to play SFXOnClick
                }
                
                // Check if this is the Render Scale button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRRenderScaleButton")
                {
                    manager.CycleRenderScale();
                    return true; // Allow native UIButton.OnClick() to play SFXOnClick
                }
                
                // Check if this is the Anti-Aliasing button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRAntiAliasingButton")
                {
                    manager.CycleAntiAliasing();
                    return true; // Allow native UIButton.OnClick() to play SFXOnClick
                }
                
                // Check if this is the Transition Overlay button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRTransitionOverlayButton")
                {
                    manager.CycleTransitionOverlay();
                    return true; // Allow native UIButton.OnClick() to play SFXOnClick
                }
                
                // Block all button clicks when panel is open or during suppress frames, unless Right.StickClick is pressed
                if (manager != null && (manager._panelOpen || manager._suppressBackFrames > 0) && !VRControllers.Right.StickClick)
                {
                    return false;
                }
                
                if (manager == null || manager._vrOptionsButton == null) return true;

                // Check if this is our VR Options button or any of its sub-menu buttons
                bool isVRButton = (__instance == manager._vrOptionsButton);
                if (!isVRButton && manager._panelOpen)
                {
                    foreach (UIButton subBtn in manager._vrSubmenuButtons)
                    {
                        if (subBtn != null && __instance == subBtn)
                        {
                            isVRButton = true;
                            break;
                        }
                    }
                }

                if (isVRButton)
                {
                    // CRITICAL FIX: If panel is open and this is a sub-menu button (World Scale), cycle the world scale
                    if (manager._panelOpen && manager._vrSubmenuButtons.Contains(__instance))
                    {
                        manager.IncrementWorldScale();
                    }
                    // Only toggle panel if this is the main VR Options button AND panel is closed
                    else if (__instance == manager._vrOptionsButton && !manager._panelOpen)
                    {
                        manager.OpenVRPanel();
                    }
                    
                    return true; // Allow original UIButton.OnClick() to run and play SFXOnClick natively
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("VRPauseMenu: Error in UIButton.OnClick prefix: " + ex.Message);
            }
            
            return true; // Allow original method to run for other buttons
        }
    }

    /// <summary>
    /// Harmony patch to handle back/cancel button in VR Options panel.
    /// Uses a prefix to block the native UIPauseMenuController.Update() from processing B/Cancel as "resume game"
    /// when our VR sub-panel is open, so pressing B only calls CloseVRPanel() and returns to main pause menu.
    /// CRITICAL FIX: Allow R3 (pause toggle) to still close the pause book while inside VR Options.
    /// </summary>
    [HarmonyPatch(typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController), "Update")]
    internal static class Patch_UIPauseMenuController_Update
    {
        private static bool Prefix(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController __instance)
        {
            VRPauseMenuManager manager = VRPauseMenuManager.Instance;
            if (manager == null) return true;

            // Always guard the label text, even when panel is closed
            manager.GuardVRButtonLabel();

            // CRITICAL FIX: Decrement suppress back frames counter every frame
            manager.DecrementSuppressBackFrames();

            if (!manager._panelOpen) return true; // Allow native Update() to run when panel is closed

            // CRITICAL FIX: Handle VR submenu input (B button closes sub-menu, A cycles World Scale)
            // but allow native Update() to continue running so R3 (pause toggle) can still close the pause book.
            // We do NOT return false here anymore - instead we let the original method run.
            manager.HandleVRSubmenuInput();
            
            // If B was pressed and panel is now closed, the original Update() will handle it normally.
            // If R3 was pressed, the original Update() will close the pause book and trigger OnDisable/OnDestroy
            // on VRPauseMenuLifecycleWatcher, which resets _panelOpen to false.
            
            return true; // Allow native Update() to run so R3 can still close the pause book
        }
    }

    /// <summary>
    /// CRITICAL FIX: Harmony prefix patch on UIPauseMenuController's back/cancel/close method to suppress
    /// native B/Back action when VR panel is open or during suppress frames after closing.
    /// This prevents pressing B inside VR Options from also triggering UIPauseMenuController's native back/resume action.
    /// </summary>
    internal class VRPanelInputHandler : MonoBehaviour
    {
        internal VRPauseMenuManager Manager;
        private Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController _pauseMenuController;

        private void Awake()
        {
            // Cache reference to UIPauseMenuController for auto-close check
            _pauseMenuController = FindObjectOfType<Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController>();
            
            // Initialize Manager reference (will be set when VRPanelInputHandler is added to a GameObject)
            if (Manager == null)
            {
                Manager = FindObjectOfType<VRPauseMenuManager>();
            }
        }

        private void OnEnable()
        {
            // Re-cache reference in case it was destroyed and recreated
            if (_pauseMenuController == null)
            {
                _pauseMenuController = FindObjectOfType<Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController>();
            }
        }

        private void Update()
        {
            // Check for Escape key (keyboard fallback)
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (Manager != null)
                {
                    Manager.CloseVRPanel();
                }
                return;
            }

            // Check for controller B button / Cancel via InControl using reflection (same approach as CheckBackButton)
            try
            {
                var activeDevice = InControl.InputManager.ActiveDevice;
                if (activeDevice != null)
                {
                    // Get the Actions property from the device
                    PropertyInfo actionsProp = activeDevice.GetType().GetProperty("Actions", BindingFlags.Instance | BindingFlags.Public);
                    if (actionsProp != null)
                    {
                        object actions = actionsProp.GetValue(activeDevice, null);
                        if (actions != null)
                        {
                            Type actionsType = actions.GetType();

                            // Check B button action
                            PropertyInfo bProp = actionsType.GetProperty("B", BindingFlags.Instance | BindingFlags.Public);
                            if (bProp != null)
                            {
                                object bAction = bProp.GetValue(actions, null);
                                if (bAction != null)
                                {
                                    PropertyInfo wasPressedProp = bAction.GetType().GetProperty("WasPressed");
                                    MethodInfo wasPressedMethod = (wasPressedProp != null) ? wasPressedProp.GetGetMethod() : null;
                                    if (wasPressedMethod != null)
                                    {
                                        bool wasPressed = (bool)wasPressedMethod.Invoke(bAction, null);
                                        if (wasPressed)
                                        {
                                            if (Manager != null)
                                            {
                                                Manager.CloseVRPanel();
                                            }
                                            return;
                                        }
                                    }
                                }
                            }

                            // Check Cancel action as fallback
                            PropertyInfo cancelProp = actionsType.GetProperty("Cancel", BindingFlags.Instance | BindingFlags.Public);
                            if (cancelProp != null)
                            {
                                object cancelAction = cancelProp.GetValue(actions, null);
                                if (cancelAction != null)
                                {
                                    PropertyInfo wasPressedProp2 = cancelAction.GetType().GetProperty("WasPressed");
                                    MethodInfo wasPressedMethod2 = (wasPressedProp2 != null) ? wasPressedProp2.GetGetMethod() : null;
                                    if (wasPressedMethod2 != null)
                                    {
                                        bool wasPressed = (bool)wasPressedMethod2.Invoke(cancelAction, null);
                                        if (wasPressed)
                                        {
                                            if (Manager != null)
                                            {
                                                Manager.CloseVRPanel();
                                            }
                                            return;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[NSLTVR] VRPanelInputHandler: Error checking controller input: " + ex.Message);
            }

            // CRITICAL FIX: Auto-close only if UIPauseMenuController is destroyed (null), NOT when disabled
            // We now hide only the UIList, not the entire controller, so checking activeInHierarchy would cause false auto-close
            if (_pauseMenuController == null)
            {
                if (Manager != null)
                {
                    Manager.CloseVRPanel();
                }
            }
        }
    }

    /// <summary>
    /// Harmony prefix patch on UIPauseMenuController.CanProcessInput to block native input processing
    /// when VR panel is open or during suppress frames. This prevents the native pause menu from
    /// processing any input while our VR overlay is active.
    /// </summary>
    [HarmonyPatch(typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController), "CanProcessInput")]
    internal static class Patch_UIPauseMenuController_CanProcessInput
    {
        private static bool Prefix(ref bool __result)
        {
            VRPauseMenuManager manager = VRPauseMenuManager.Instance;
            
            // Block input processing when panel is open or during suppress frames
            if (manager != null && (manager._panelOpen || manager._suppressBackFrames > 0))
            {
                __result = false;
                return false; // Prevent original method from running
            }
            
            return true; // Allow original method to run normally
        }
    }

    /// <summary>
    /// Harmony prefix patch on PlayableDirector.Play to block animation playback when VR panel is open.
    /// This prevents cutscenes or animations from playing while the VR Options sub-menu is active.
    /// </summary>
    [HarmonyPatch(typeof(UnityEngine.Playables.PlayableDirector), "Play", new System.Type[] { })]
    internal static class Patch_PlayableDirector_Play
    {
        private static bool Prefix(UnityEngine.Playables.PlayableDirector __instance)
        {
            VRPauseMenuManager manager = VRPauseMenuManager.Instance;
            
            // Block PlayableDirector.Play when panel is open, during suppress frames, and B button is not held
            if (manager != null && (manager._panelOpen || manager._suppressBackFrames > 0) && !VRControllers.Right.StickClick)
            {
                Plugin.Log.LogDebug("[VRPauseMenu] Blocked PlayableDirector.Play on '" + __instance.name + "'");
                return false; // Prevent original method from running
            }
            
            return true; // Allow original method to run normally
        }
    }

    /// <summary>
    /// Harmony prefix patch on UIResumeOnClick.OnClick to block the unpause/close chain
    /// when VR panel is open or during suppress frames. This prevents the native resume button
    /// from triggering while our VR overlay is active.
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_UIResumeOnClick_OnClick
    {
        static System.Reflection.MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName("UIResumeOnClick");
            if (t == null)
            {
                Plugin.Log.LogWarning("[VRPauseMenu] Could not find type 'UIResumeOnClick' for Harmony patch.");
                return null;
            }
            return AccessTools.Method(t, "OnClick");
        }

        private static bool Prefix()
        {
            VRPauseMenuManager manager = VRPauseMenuManager.Instance;
            
            // Block OnClick when panel is open, during suppress frames, and right stick click is not held
            if (manager != null && (manager._panelOpen || manager._suppressBackFrames > 0) && !VRControllers.Right.StickClick)
            {
                return false; // Prevent original method from running
            }
            
            return true; // Allow original method to run normally
        }
    }
}