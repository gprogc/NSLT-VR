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
        private UIButton _statusHudButton;
        private UIButton _cameraIntroButton;
        private TMP_Text _worldScaleLabel;
        private TMP_Text _cameraModeLabel;
        private TMP_Text _snapAngleLabel;
        private TMP_Text _desktopViewLabel;
        private TMP_Text _renderScaleLabel;
        private TMP_Text _antiAliasingLabel;
        private TMP_Text _transitionOverlayLabel;
        private TMP_Text _statusHudLabel;
        private TMP_Text _cameraIntroLabel;
        
        // World Scale preset values for interactive selector
        private static readonly float[] worldScalePresets = { 1f, 3f, 5f, 8f, 10f, 12f, 15f, 20f, 25f };
        private int _currentWorldScalePresetIndex = 5; // Default to 12x (index 5)
        
        // Camera Mode preset values for interactive selector
        // Includes YawFollowMode enum values: Snap, Smooth (Fixed removed from menu presets)
        private static readonly YawFollowMode[] cameraModePresets = { YawFollowMode.Snap, YawFollowMode.Smooth };
        private int _currentCameraModePresetIndex = 0; // Default to Snap (index 0)

        // Snap Angle preset values for interactive selector
        private static readonly float[] snapAnglePresets = { 5f, 10f, 15f, 20f, 30f, 45f, 60f, 90f };
        private int _currentSnapAnglePresetIndex = 4; // Default to 30 degrees (index 4) to match Plugin.SnapAngle default

        // Desktop View preset values for interactive selector
        private static readonly DesktopViewMode[] desktopViewPresets = { DesktopViewMode.Mirror, DesktopViewMode.Spectator };
        private int _currentDesktopViewPresetIndex = 0; // Default to Mirror (index 0)

        // Render Scale preset values for interactive selector
        private static readonly float[] renderScalePresets = { 0.6f, 0.8f, 1.0f, 1.2f, 1.4f, 1.5f };
        private int _currentRenderScalePresetIndex = 2; // Default to 1.0x (index 2)

        // Anti-Aliasing preset values for interactive selector
        private static readonly string[] antiAliasingPresets = { "Off", "FXAA2", "FXAA3Console", "NFAA", "SSAA" };
        private int _currentAntiAliasingPresetIndex = 2; // Default to FXAA3Console (index 2)

        // Transition Overlay preset values for interactive selector
        private static readonly TransitionOverlayMode[] transitionOverlayPresets = { TransitionOverlayMode.None, TransitionOverlayMode.Transparent, TransitionOverlayMode.Opaque };
        private int _currentTransitionOverlayPresetIndex = 0; // Default to None (index 0)

        // Status HUD preset values for interactive selector
        private static readonly StatusHudMode[] statusHudPresets = { StatusHudMode.Enabled, StatusHudMode.Disabled };
        private int _currentStatusHudPresetIndex = 0; // Default to Enabled (index 0)

        // Camera Intro preset values for interactive selector
        private static readonly CameraIntroMode[] cameraIntroPresets = { CameraIntroMode.Enabled, CameraIntroMode.Disabled };
        private int _currentCameraIntroPresetIndex = 0; // Default to Enabled (index 0)

        // Original pause menu buttons to restore when closing sub-menu
        internal List<UIButton> _originalPauseMenuButtons = new List<UIButton>();
        
        // Cached references from the pause menu controller for back-button handling
        private object _pauseMenuController;
        private FieldInfo _actionsField;
        private PropertyInfo _backActionProp;
        private PropertyInfo _closeActionProp;
        
        // Controller input state for B button, A button, and stick navigation
        internal bool _lastBPressed;
        private bool _lastAPressed;

        // CRITICAL FIX: Suppress native back/cancel action for N frames after closing VR panel
        // This prevents UIPauseMenuController's native B/Back handler from also triggering resume/close
        internal int _suppressBackFrames = 0;

        // Set by Cycle* helpers when a config value actually changes; consumed by
        // CloseVRPanel() so Config.Save() runs only when the panel session dirtied state.
        private bool _vrSettingsDirty;

        // CRITICAL FIX: Guard flag to prevent VRPauseMenuLifecycleWatcher.OnDisable from clearing
        // _originalPauseMenuButtons while CloseVRPanel() is actively running.
        private static bool _isClosingPanel;

        // CRITICAL FIX: Guard flag to prevent Timeline ActivationMixerPlayable.SettingActive from
        // triggering OnDisable/OnDestroy that clears _panelOpen before B button can be processed.
        // Set to true during Timeline page-flip animations to ignore lifecycle callbacks.
        private static bool _isTimelineFlipping;

        // Active RescanHeadersAfterFlip / ClearTimelineFlipFlagAfterDelay coroutines, so
        // ClearSceneReferences()/OnDestroy() can stop them instead of letting them touch
        // cleared scene references after teardown. _isTearingDown is a second guard for
        // coroutines that resume after a yield during teardown.
        private readonly List<Coroutine> _trackedCoroutines = new List<Coroutine>();
        private bool _isTearingDown;

        // Multi-header tracking: collect ALL TMP_Text headers matching "main menu" or "pause menu"
        private class HeaderInfo
        {
            public TMPro.TMP_Text tmpText;
            public Text uiText;
            public string originalText;
            public List<Component> iLocComponents = new List<Component>();
        }
        private List<HeaderInfo> _collectedHeaders = new List<HeaderInfo>();

        // Hierarchy guard: header / I2.Loc mutation must only ever touch objects
        // inside the active pause menu. A transform is in scope only if it is
        // under pauseMenuController.transform.root or under the
        // UI/UIPawsMenu/Visual/Book subtree resolved from that root. Fails
        // closed (false) when the controller/root is unavailable, so a stale
        // or scene-wide search can never mutate unrelated UI.
        private static bool IsTransformInPauseMenuHierarchy(Transform t, Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController pauseMenuController)
        {
            if (t == null || pauseMenuController == null || pauseMenuController.transform == null) return false;
            Transform root = pauseMenuController.transform.root;
            if (root == null) return false;
            Transform cursor = t;
            while (cursor != null)
            {
                if (cursor == root) return true;
                cursor = cursor.parent;
            }
            Transform book = root.Find("UI/UIPawsMenu/Visual/Book");
            if (book == null) return false;
            cursor = t;
            while (cursor != null)
            {
                if (cursor == book) return true;
                cursor = cursor.parent;
            }
            return false;
        }

        private static bool IsComponentInPauseMenuHierarchy(Component comp, Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController pauseMenuController)
        {
            if (comp == null || comp.transform == null) return false;
            return IsTransformInPauseMenuHierarchy(comp.transform, pauseMenuController);
        }

        // Collects I2.Loc components on the header's own GameObject only
        // (no GetComponentsInChildren walk, which could escape the header).
        private static void CollectHeaderILocComponents(HeaderInfo header, Component textComponent)
        {
            if (header == null || textComponent == null || textComponent.gameObject == null) return;
            Component[] comps = textComponent.gameObject.GetComponents<Component>();
            if (comps == null) return;
            for (int i = 0; i < comps.Length; i++)
            {
                Component comp = comps[i];
                if (comp == null) continue;
                string fullName = comp.GetType().FullName;
                if (fullName != null && fullName.StartsWith("I2.Loc", StringComparison.Ordinal))
                {
                    header.iLocComponents.Add(comp);
                }
            }
        }

        private static void DisableHeaderILocComponents(HeaderInfo header)
        {
            if (header == null || header.iLocComponents == null) return;
            for (int i = 0; i < header.iLocComponents.Count; i++)
            {
                Behaviour behaviour = header.iLocComponents[i] as Behaviour;
                if (behaviour != null) behaviour.enabled = false;
            }
        }

        private static void ReEnableHeaderILocComponents(HeaderInfo header)
        {
            if (header == null || header.iLocComponents == null) return;
            for (int i = 0; i < header.iLocComponents.Count; i++)
            {
                Behaviour behaviour = header.iLocComponents[i] as Behaviour;
                if (behaviour != null) behaviour.enabled = true;
            }
        }
        
        // Cached UIList reference for performance
        private UIList _cachedUIList;

        // Typed pause-menu controller cache (avoids repeated FindObjectOfType in Open/Close/GetUIListSelectedIndex).
        private Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController _cachedPauseMenuController;

        // Cached reflection handles (resolved once, lazily; null means "not found" after first resolution).
        private static bool _reflectionCacheReady;
        private static FieldInfo _cachedButtonLabelField;
        private static FieldInfo[] _cachedUIButtonDelegateFields;
        private static FieldInfo[] _cachedUIButtonUnityEventFields;
        private static FieldInfo _cachedSfxOnClickField;
        private static PropertyInfo _cachedUIButtonSelectedProp;
        private static MethodInfo _cachedUIButtonOnDeselectMethod;
        private static MethodInfo _cachedUIButtonUnhighlightMethod;
        private static MethodInfo _cachedUIButtonOnSelectMethod;
        private static MethodInfo _cachedUIButtonSetHighlightedMethod;
        private static MethodInfo _cachedUIButtonPlayClickSoundMethod;
        private static FieldInfo _cachedControllerMyUIListField;
        private static FieldInfo _cachedControllerMyListVisualRootField;
        private static FieldInfo _cachedUIListNavBackActionField;
        private static PropertyInfo _cachedUIListNavBackActionProp;
        private static MethodInfo _cachedUIListDoLayoutMethod;
        private static MethodInfo _cachedUIListSetSelectionMethod;
        private static MethodInfo _cachedUIListRefreshHighlightMethod;
        private static FieldInfo _cachedUIListSelectedIndexField;
        private static FieldInfo _cachedUIListCurrentIndexField;
        private static PropertyInfo _cachedUIListSelectionIndexProp;

        // Cached "VR Options" button label components (rebuilt only when _vrOptionsButton changes).
        // TMP_Text covers both TextMeshPro (3D) and TextMeshProUGUI (UI); the pause-menu
        // buttons use TextMeshProUGUI, so caching only TextMeshPro missed the real label.
        private UIButton _labelCacheButton;
        private TMP_Text _cachedVrOptionsLabel;
        private Text[] _cachedVrOptionsTexts;
        private TMP_Text[] _cachedVrOptionsTmps;

        // Non-public instance fields are NOT returned by Type.GetField for derived types,
        // so walk the base-type chain when resolving _buttonLabel on UIButton.
        private static FieldInfo FindInstanceField(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }

        private static void EnsureReflectionCache()
        {
            if (_reflectionCacheReady) return;
            _reflectionCacheReady = true;
            const BindingFlags inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            _cachedButtonLabelField = FindInstanceField(typeof(UIButton), "_buttonLabel");
            _cachedSfxOnClickField = typeof(UIButton).GetField("SFXOnClick", inst);
            _cachedUIButtonSelectedProp = typeof(UIButton).GetProperty("Selected", inst);
            _cachedUIButtonOnDeselectMethod = typeof(UIButton).GetMethod("OnDeselect", inst);
            _cachedUIButtonUnhighlightMethod = typeof(UIButton).GetMethod("Unhighlight", inst);
            _cachedUIButtonOnSelectMethod = typeof(UIButton).GetMethod("OnSelect", inst);
            _cachedUIButtonSetHighlightedMethod = typeof(UIButton).GetMethod("SetHighlighted", inst);
            _cachedUIButtonPlayClickSoundMethod = typeof(UIButton).GetMethod("PlayClickSound", inst);
            _cachedControllerMyUIListField = typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController).GetField("_myUIList", BindingFlags.Instance | BindingFlags.NonPublic);
            _cachedControllerMyListVisualRootField = typeof(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController).GetField("_myListVisualRoot", BindingFlags.Instance | BindingFlags.NonPublic);
            _cachedUIListNavBackActionField = typeof(UIList).GetField("NavBackAction", inst);
            _cachedUIListNavBackActionProp = typeof(UIList).GetProperty("NavBackAction", inst);
            _cachedUIListDoLayoutMethod = typeof(UIList).GetMethod("DoLayout", inst);
            _cachedUIListSetSelectionMethod = typeof(UIList).GetMethod("SetSelection", inst);
            _cachedUIListRefreshHighlightMethod = typeof(UIList).GetMethod("RefreshHighlight", inst);
            _cachedUIListSelectedIndexField = typeof(UIList).GetField("SelectedIndex", inst);
            _cachedUIListCurrentIndexField = typeof(UIList).GetField("CurrentIndex", inst);
            _cachedUIListSelectionIndexProp = typeof(UIList).GetProperty("SelectionIndex", inst);
            // UIButton click-delegate / UnityEvent fields, resolved once so
            // InjectVRButton() does not re-scan the type on every injection.
            string[] delegateFieldNames = new string[] { "onClick", "OnClick", "clickAction", "ClickAction", "_onClick", "_clickAction" };
            var delegateFields = new System.Collections.Generic.List<FieldInfo>();
            foreach (string fieldName in delegateFieldNames)
            {
                FieldInfo f = FindInstanceField(typeof(UIButton), fieldName);
                if (f != null) delegateFields.Add(f);
            }
            _cachedUIButtonDelegateFields = delegateFields.ToArray();
            var unityEventFields = new System.Collections.Generic.List<FieldInfo>();
            foreach (FieldInfo f in typeof(UIButton).GetFields(inst))
            {
                if (typeof(UnityEngine.Events.UnityEvent).IsAssignableFrom(f.FieldType)) unityEventFields.Add(f);
            }
            _cachedUIButtonUnityEventFields = unityEventFields.ToArray();
        }

        private Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController GetCachedPauseMenuController()
        {
            if (_cachedPauseMenuController != null) return _cachedPauseMenuController;
            _cachedPauseMenuController = FindObjectOfType<Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController>();
            return _cachedPauseMenuController;
        }

        private UIList GetCachedUIList(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController controller)
        {
            if (_cachedUIList != null) return _cachedUIList;
            if (controller == null) return null;
            EnsureReflectionCache();
            if (_cachedControllerMyUIListField == null) return null;
            _cachedUIList = _cachedControllerMyUIListField.GetValue(controller) as UIList;
            return _cachedUIList;
        }

        private GameObject GetCachedListVisualRoot(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController controller)
        {
            if (controller == null) return null;
            EnsureReflectionCache();
            if (_cachedControllerMyListVisualRootField == null) return null;
            return _cachedControllerMyListVisualRootField.GetValue(controller) as GameObject;
        }

        private void EnsureVrOptionsLabelCache()
        {
            if (_labelCacheButton == _vrOptionsButton && _cachedVrOptionsTmps != null) return;
            _labelCacheButton = _vrOptionsButton;
            _cachedVrOptionsLabel = null;
            _cachedVrOptionsTexts = null;
            _cachedVrOptionsTmps = null;
            if (_vrOptionsButton == null) return;
            EnsureReflectionCache();
            if (_cachedButtonLabelField != null)
                _cachedVrOptionsLabel = _cachedButtonLabelField.GetValue(_vrOptionsButton) as TMP_Text;
            _cachedVrOptionsTexts = _vrOptionsButton.GetComponentsInChildren<Text>(true);
            _cachedVrOptionsTmps = _vrOptionsButton.GetComponentsInChildren<TMP_Text>(true);
        }

        private static void SetUIButtonSelected(UIButton btn, bool value)
        {
            EnsureReflectionCache();
            if (_cachedUIButtonSelectedProp != null && _cachedUIButtonSelectedProp.CanWrite)
                _cachedUIButtonSelectedProp.SetValue(btn, value, null);
        }

        private static void InvokeUIButtonMethod(UIButton btn, MethodInfo method, object[] args)
        {
            if (method != null && btn != null) method.Invoke(btn, args);
        }

        internal static void PlayCachedClickSound(UIButton button)
        {
            if (button == null) return;
            EnsureReflectionCache();
            InvokeUIButtonMethod(button, _cachedUIButtonPlayClickSoundMethod, null);
        }
        
        // Cached PlayableDirector components for page flip animations
        private UnityEngine.Playables.PlayableDirector _flutterPagesForward;
        private UnityEngine.Playables.PlayableDirector _flutterPagesBackward;

        // Cached Wwise click sound event names for VR buttons
        internal static string _clickSfxEvent = null;
        internal static string _backSfxEvent = null;
        private static MethodInfo _akPostEventMethod = null;
        private static Type _akSoundEngineType = null;
        private static MethodInfo _akRegisterGameObjMethod = null;
        private static GameObject _lastRegisteredEmitter = null;

        /// <summary>
        /// Ensures AkSoundEngine.PostEvent reflection lookup is completed.
        /// Called once during InjectVRButton() to guarantee first-click sound works immediately.
        /// </summary>
        internal static void EnsureAkSoundEngine()
        {
            // Always try to cache both methods, even if one is already populated
            bool needsPostEvent = (_akPostEventMethod == null);
            bool needsRegisterGameObj = (_akRegisterGameObjMethod == null);
            
            if (!needsPostEvent && !needsRegisterGameObj) return;

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                _akSoundEngineType = assembly.GetType("AkSoundEngine");
                if (_akSoundEngineType != null)
                {
                    if (needsPostEvent)
                    {
                        _akPostEventMethod = _akSoundEngineType.GetMethod("PostEvent", new Type[] { typeof(string), typeof(GameObject) });
                    }
                    if (needsRegisterGameObj)
                    {
                        _akRegisterGameObjMethod = _akSoundEngineType.GetMethod("RegisterGameObj", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(GameObject) }, null);
                    }
                    
                    if (_akPostEventMethod != null && _akRegisterGameObjMethod != null)
                    {
                        return;
                    }
                }
            }

            if (needsPostEvent)
            {
                Plugin.Log.LogWarning("[NSLTVR] Could not find AkSoundEngine.PostEvent method");
            }
            if (needsRegisterGameObj)
            {
                Plugin.Log.LogWarning("[NSLTVR] Could not find AkSoundEngine.RegisterGameObj method");
            }
        }

        /// <summary>
        /// Plays a Wwise UI sound event using AkSoundEngine.PostEvent.
        /// </summary>
        internal static void PlayUISound(string eventName, GameObject targetObj)
        {
            if (string.IsNullOrEmpty(eventName))
            {
                Plugin.Log.LogWarning("[NSLTVR] PlayUISound called with null/empty event name");
                return;
            }

            try
            {
                // Ensure AkSoundEngine is cached (safe fallback if InjectVRButton wasn't called)
                if (_akPostEventMethod == null)
                {
                    EnsureAkSoundEngine();
                    if (_akPostEventMethod == null)
                    {
                        return;
                    }
                }

                // Use targetObj or fallback to persistent UI GameObject
                // CRITICAL: Do NOT use freshly cloned VR buttons as emitter - they lack AkGameObj registration on first click
                // Instead, prioritize the pause menu controller (always registered) or AudioListener/Camera.main
                GameObject soundTarget = targetObj;
                
                // Treat destroyed or inactive _lastRegisteredEmitter as stale
                bool isStaleEmitter = (_lastRegisteredEmitter == null || !_lastRegisteredEmitter.activeInHierarchy);
                
                if (soundTarget == null)
                {
                    // Try pause menu controller first (always has registered AkGameObj)
                    if (_instance != null && _instance._pauseMenuController != null)
                    {
                        var controllerType = _instance._pauseMenuController.GetType();
                        var gameObjectField = controllerType.GetField("gameObject", BindingFlags.Instance | BindingFlags.Public);
                        if (gameObjectField != null)
                        {
                            soundTarget = gameObjectField.GetValue(_instance._pauseMenuController) as GameObject;
                        }
                    }
                    // Try AudioListener as second fallback (guaranteed to have AkGameObj when paused)
                    if (soundTarget == null)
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

                // Register emitter with Wwise if this is a new emitter or if previous emitter is stale
                if (soundTarget != _lastRegisteredEmitter || isStaleEmitter)
                {
                    try
                    {
                        if (_akRegisterGameObjMethod != null)
                        {
                            _akRegisterGameObjMethod.Invoke(null, new object[] { soundTarget });
                            _lastRegisteredEmitter = soundTarget;
                        }
                    }
                    catch (Exception regEx)
                    {
                        Plugin.Log.LogWarning("[NSLTVR] Failed to register emitter with Wwise: " + regEx.Message);
                    }
                }

                _akPostEventMethod.Invoke(null, new object[] { eventName, soundTarget });
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[NSLTVR] Error playing UI sound '" + eventName + "': " + ex.Message);
            }
        }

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

        // Starts a coroutine and tracks its handle so teardown can stop it.
        // The wrapper removes its own handle on completion: this manager is a
        // DontDestroyOnLoad singleton and OnDisable does not clear the list,
        // so without self-removal completed handles accumulated unboundedly
        // across repeated pause/unpause cycles.
        private Coroutine StartTrackedCoroutine(System.Collections.IEnumerator routine)
        {
            Coroutine[] holder = new Coroutine[1];
            Coroutine handle = StartCoroutine(TrackedWrapper(routine, holder));
            holder[0] = handle;
            if (handle != null) _trackedCoroutines.Add(handle);
            return handle;
        }

        private System.Collections.IEnumerator TrackedWrapper(System.Collections.IEnumerator routine, Coroutine[] holder)
        {
            yield return routine;
            if (holder[0] != null) _trackedCoroutines.Remove(holder[0]);
        }

        // Stops every tracked coroutine and clears the handle list. Safe to call
        // repeatedly and when no coroutines are active.
        private void StopTrackedCoroutines()
        {
            for (int i = 0; i < _trackedCoroutines.Count; i++)
            {
                Coroutine handle = _trackedCoroutines[i];
                if (handle != null) StopCoroutine(handle);
            }
            _trackedCoroutines.Clear();
        }

        /// <summary>
        /// Clears all scene references to prevent stale state when the pause menu is destroyed.
        /// Called from OnDestroy() to ensure clean state for future pause menu sessions.
        /// </summary>
        internal void ClearSceneReferences()
        {
            _isTearingDown = true;
            // Teardown can bypass CloseVRPanel()/DecrementSuppressBackFrames(), so
            // never leave _suppressBackFrames stranded > 0 when the pause
            // controller stops updating (it would block PlayableDirector.Play
            // and other back-action handling indefinitely).
            _suppressBackFrames = 0;
            // Never leave the timeline-flip guard stuck true if teardown stops
            // ClearTimelineFlipFlagAfterDelay before it can clear the flag.
            _isTimelineFlipping = false;
            StopTrackedCoroutines();
            // Teardown can bypass CloseVRPanel() (watcher OnDisable/OnDestroy,
            // manager OnDestroy); persist any unsaved VR setting changes so
            // they are not silently lost. Null-safe: Plugin.Instance and
            // Plugin.Config may both be gone during shutdown.
            if (_vrSettingsDirty)
            {
                _vrSettingsDirty = false;
                Plugin.SaveConfig();
            }
            _pauseMenuController = null;
            _vrOptionsButton = null;
            _savedNavBackActionGO = null;
            _flutterPagesForward = null;
            _flutterPagesBackward = null;
            _lastRegisteredEmitter = null;
            _cachedUIList = null;
            _cachedPauseMenuController = null;
            _labelCacheButton = null;
            _cachedVrOptionsLabel = null;
            _cachedVrOptionsTexts = null;
            _cachedVrOptionsTmps = null;
            _collectedHeaders.Clear();
            _originalPauseMenuButtons.Clear();
            _vrSubmenuButtons.Clear();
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
            _isTearingDown = false;
            _panelOpen = false;
            _suppressBackFrames = 0;
            _vrSubmenuButtons.Clear();
            _originalPauseMenuButtons.Clear();

            // Pre-cache AkSoundEngine.PostEvent so first click in VR Options plays sound immediately
            EnsureAkSoundEngine();

            var controllerType = pauseMenuController.GetType();

            // Cache InControl action fields for back-button handling
            _pauseMenuController = pauseMenuController;
            _cachedPauseMenuController = pauseMenuController as Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController;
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

            // Cache the UIList reference for performance
            _cachedUIList = uiList;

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
                EnsureReflectionCache();
                if (_cachedButtonLabelField != null)
                {
                    TMP_Text label = _cachedButtonLabelField.GetValue(btn) as TMP_Text;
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

            // Fallback: if we couldn't identify Game Options by label, try multiple strategies
            if (templateButton == null)
            {
                // Plugin.Log.LogWarning("VRPauseMenu: Could not find Game Options by label, trying fallback strategies");
                
                // Strategy 1: Try to find by checking button child labels with more flexible matching
                for (int i = 0; i < rootMenuOptions.Length; i++)
                {
                    var option = rootMenuOptions.GetValue(i);
                    UIButton btn = menuButtonProp.GetValue(option, null) as UIButton;
                    if (btn == null) continue;
                    
                    // Check all text components on the button
                    TMP_Text[] tmpComponents = btn.GetComponentsInChildren<TMP_Text>(true);
                    foreach (var tmp in tmpComponents)
                    {
                        if (tmp != null && tmp.text != null)
                        {
                            string trimmedText = tmp.text.Trim().ToLowerInvariant();
                            // Match "game options", "options", or "settings" (case-insensitive, trimmed)
                            if (trimmedText.Contains("game option") || trimmedText.Contains("options") || trimmedText.Contains("settings"))
                            {
                                templateButton = btn;
                                gameOptionsIndex = i;
                                break;
                            }
                        }
                    }
                    if (templateButton != null) break;
                }
                
                // Strategy 2: Use the third button (index 2) as Game Options, or last valid one
                if (templateButton == null)
                {
                    // Plugin.Log.LogWarning("VRPauseMenu: Child label match failed, falling back to index-based selection (index 2)");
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
            }

            if (templateButton == null)
            {
                Plugin.Log.LogWarning("VRPauseMenu: Could not find any template button");
                return;
            }

            // Destroy any existing VR Options button to prevent duplicates on repeated Start() calls
            if (_vrOptionsButton != null)
            {
                Destroy(_vrOptionsButton.gameObject);
                _vrOptionsButton = null;
            }

            // Clone the Game Options button
            _vrOptionsButton = Instantiate(templateButton, listVisualRoot.transform);
            _vrOptionsButton.name = "VROptionsButton";

            // Cache the SFXOnClick field from the template button for Wwise click sound
            try
            {
                EnsureReflectionCache();
                if (_cachedSfxOnClickField != null)
                {
                    _clickSfxEvent = _cachedSfxOnClickField.GetValue(_vrOptionsButton) as string;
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
            // (Action, UnityEvent, OnClick delegates). Field handles are resolved
            // once in EnsureReflectionCache() instead of re-scanning UIButton
            // on every injection.
            EnsureReflectionCache();
            if (_cachedUIButtonDelegateFields != null)
            {
                foreach (FieldInfo field in _cachedUIButtonDelegateFields)
                {
                    field.SetValue(_vrOptionsButton, null);
                }
            }

            // Also clear any UnityEvent fields that might be wired to pause menu actions.
            if (_cachedUIButtonUnityEventFields != null)
            {
                foreach (FieldInfo field in _cachedUIButtonUnityEventFields)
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
            EnsureReflectionCache();
            if (_cachedButtonLabelField != null)
            {
                TMP_Text label = _cachedButtonLabelField.GetValue(_vrOptionsButton) as TMP_Text;
                if (label != null && label.text != "VR Options")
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
            
            var vrOptionsTmpComponents = _vrOptionsButton.GetComponentsInChildren<TMP_Text>(true);
            foreach (var tmp in vrOptionsTmpComponents)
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
            var pauseMenuController = GetCachedPauseMenuController();
            if (pauseMenuController == null)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: UIPauseMenuController not found, aborting");
                return;
            }

            // Task 3: Collect ALL TMP_Text headers matching "main menu" or "pause menu" (case-insensitive, trimmed)
            try
            {
                var controllerTransform = pauseMenuController.transform;
                if (controllerTransform != null)
                {
                    // CRITICAL FIX: Search under controllerTransform.root (matching diagnostic dump scope)
                    var root = controllerTransform.root;
                    
                    // Clear previous collection
                    _collectedHeaders.Clear();
                    
                    // Search for ALL TMP_Text components in the entire hierarchy under root
                    var allTMP = root.GetComponentsInChildren<TMPro.TMP_Text>(true);

                    // Collect ALL headers matching "main menu" or "pause menu" (trimmed, case-insensitive)
                    foreach (var tmp in allTMP)
                    {
                        if (tmp != null && tmp.text != null && tmp.text.Length > 0
                            && IsComponentInPauseMenuHierarchy(tmp, pauseMenuController))
                        {
                            string trimmedText = tmp.text.Trim();
                            string lowerText = trimmedText.ToLowerInvariant();

                            // Match "main menu" or "pause menu" exactly (case-insensitive, trimmed)
                            if (lowerText == "main menu" || lowerText == "pause menu")
                            {
                                HeaderInfo header = new HeaderInfo();
                                header.tmpText = tmp;
                                header.originalText = tmp.text;

                                // Cache I2.Loc components on this header's own GameObject only.
                                CollectHeaderILocComponents(header, tmp);

                                _collectedHeaders.Add(header);
                            }
                        }
                    }

                    // Legacy UnityEngine.UI.Text headers: tracked so RestorePauseMenuTitle()
                    // can restore them (previously only mutated by RescanHeadersAfterFlip).
                    var allLegacyText = root.GetComponentsInChildren<Text>(true);
                    foreach (var txt in allLegacyText)
                    {
                        if (txt != null && txt.text != null && txt.text.Length > 0
                            && IsComponentInPauseMenuHierarchy(txt, pauseMenuController))
                        {
                            string lowerText = txt.text.Trim().ToLowerInvariant();
                            if (lowerText == "main menu" || lowerText == "pause menu")
                            {
                                HeaderInfo header = new HeaderInfo();
                                header.uiText = txt;
                                header.originalText = txt.text;
                                CollectHeaderILocComponents(header, txt);
                                _collectedHeaders.Add(header);
                            }
                        }
                    }
                    
                    // Cache PlayableDirector components for page flip animations
                    // Search under controllerTransform.root (same scope as diagnostic dump)
                    var directors = root.GetComponentsInChildren<UnityEngine.Playables.PlayableDirector>(true);
                    foreach (var dir in directors)
                    {
                        if (dir != null)
                        {
                            string dirName = dir.gameObject.name.ToLowerInvariant();
                            if (dirName.Contains("flutterpagestimeline") || dirName.Contains("flutterpagesforward"))
                            {
                                _flutterPagesForward = dir;
                            }
                            else if (dirName.Contains("flutterpagesbackwardstimeline") || dirName.Contains("flutterpagesbackward"))
                            {
                                _flutterPagesBackward = dir;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[NSLTVR] OpenVRPanel: Error discovering title: " + ex.Message);
            }

            // Save original title text and override ALL collected headers with "VR Options"
            // Guarded: never mutate headers while tearing down, and only touch
            // headers still inside the active pause menu hierarchy.
            if (!_isTearingDown)
            {
                try
                {
                    // Override all collected headers
                    foreach (var header in _collectedHeaders)
                    {
                        if (header.tmpText != null && header.tmpText.text != "VR Options"
                            && IsComponentInPauseMenuHierarchy(header.tmpText, pauseMenuController))
                        {
                            header.tmpText.text = "VR Options";
                            header.tmpText.ForceMeshUpdate();
                        }
                        if (header.uiText != null && header.uiText.text != "VR Options"
                            && IsComponentInPauseMenuHierarchy(header.uiText, pauseMenuController))
                        {
                            header.uiText.text = "VR Options";
                        }
                    }

                    // Disable ALL I2.Loc components on all collected headers to prevent localization overrides
                    foreach (var header in _collectedHeaders)
                    {
                        Component anchor = header.tmpText != null ? (Component)header.tmpText : (Component)header.uiText;
                        if (anchor != null && IsComponentInPauseMenuHierarchy(anchor, pauseMenuController))
                        {
                            DisableHeaderILocComponents(header);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning("[NSLTVR] OpenVRPanel: Error setting title: " + ex.Message);
                }
            }

            // Play the forward page flip animation when opening VR Options
            try
            {
                if (_flutterPagesForward != null)
                {
                    // CRITICAL FIX: Set guard flag to prevent Timeline ActivationMixerPlayable.SettingActive
                    // from triggering OnDisable/OnDestroy that clears _panelOpen before B button can be processed.
                    _isTimelineFlipping = true;
                    _flutterPagesForward.Play();
                    // CRITICAL FIX: Keep _isTimelineFlipping active for the duration of the Timeline animation
                    // by starting a coroutine that clears the flag after the Timeline completes.
                    StartTrackedCoroutine(ClearTimelineFlipFlagAfterDelay(_flutterPagesForward));
                }
                else
                {
                    Plugin.Log.LogWarning("[NSLTVR] OpenVRPanel: FlutterPagesForward PlayableDirector not found");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[NSLTVR] OpenVRPanel: Error playing forward timeline: " + ex.Message);
                _isTimelineFlipping = false;
            }

            // CRITICAL FIX: Schedule post-flip re-scan to collect headers that become visible after page flip animation
            // Search under controllerTransform.root AND UI/UIPawsMenu/Visual/Book (deduplicated)
            StartTrackedCoroutine(RescanHeadersAfterFlip(pauseMenuController));

            EnsureReflectionCache();
            if (_cachedControllerMyUIListField == null)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: Could not find _myUIList field");
                return;
            }

            UIList uiList = GetCachedUIList(pauseMenuController);
            if (uiList == null)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: _myUIList is null");
                return;
            }

            if (_cachedControllerMyListVisualRootField == null)
            {
                Plugin.Log.LogError("[NSLTVR] OpenVRPanel: Could not find _myListVisualRoot field");
                return;
            }

            GameObject listVisualRoot = GetCachedListVisualRoot(pauseMenuController);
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
                EnsureReflectionCache();
                if (_cachedUIListNavBackActionField != null)
                {
                    _savedNavBackActionGO = _cachedUIListNavBackActionField.GetValue(uiList) as GameObject;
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
                    EnsureReflectionCache();
                    if (_cachedUIButtonOnDeselectMethod != null)
                    {
                        InvokeUIButtonMethod(btn, _cachedUIButtonOnDeselectMethod, null);
                    }

                    // Also try setting Selected property to false if it exists
                    SetUIButtonSelected(btn, false);

                    // Also try Unhighlight method
                    if (_cachedUIButtonUnhighlightMethod != null)
                    {
                        InvokeUIButtonMethod(btn, _cachedUIButtonUnhighlightMethod, null);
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

            // Create World Scale button using helper method
            CreateVRSubmenuButton("VRWorldScaleButton", CycleWorldScale, FormatWorldScaleLabel(Plugin.WorldScale.Value),
                ref _worldScaleButton, ref _worldScaleLabel, listObjects, listVisualRoot.transform);
            UpdateWorldScaleLabel(); // Call UpdateWorldScaleLabel to ensure proper formatting

            // Create Camera Mode button using helper method
            CreateVRSubmenuButton("VRCameraModeButton", CycleCameraMode, FormatCameraModeLabel(Plugin.YawMode.Value),
                ref _cameraModeButton, ref _cameraModeLabel, listObjects, listVisualRoot.transform);

            // Create Snap Angle button using helper method
            CreateVRSubmenuButton("VRSnapAngleButton", CycleSnapAngle, FormatSnapAngleLabel(Plugin.SnapAngle.Value),
                ref _snapAngleButton, ref _snapAngleLabel, listObjects, listVisualRoot.transform);

            // Create Desktop View button using helper method
            CreateVRSubmenuButton("VRDesktopViewButton", CycleDesktopView, FormatDesktopViewLabel(Plugin.DesktopView.Value),
                ref _desktopViewButton, ref _desktopViewLabel, listObjects, listVisualRoot.transform);

            // Create Render Scale button using helper method
            CreateVRSubmenuButton("VRRenderScaleButton", CycleRenderScale, FormatRenderScaleLabel(Plugin.EyeResolutionScale.Value),
                ref _renderScaleButton, ref _renderScaleLabel, listObjects, listVisualRoot.transform);

            // Create Anti-Aliasing button using helper method
            CreateVRSubmenuButton("VRAntiAliasingButton", CycleAntiAliasing, FormatAntiAliasingLabel(Plugin.EyeAntiAliasing.Value),
                ref _antiAliasingButton, ref _antiAliasingLabel, listObjects, listVisualRoot.transform);

            // Create Status HUD button using helper method
            CreateVRSubmenuButton("VRStatusHudButton", CycleStatusHud, FormatStatusHudLabel(Plugin.StatusHud.Value),
                ref _statusHudButton, ref _statusHudLabel, listObjects, listVisualRoot.transform);

            // Create Camera Intro button using helper method
            CreateVRSubmenuButton("VRCameraIntroButton", CycleCameraIntro, FormatCameraIntroLabel(Plugin.CameraIntro.Value),
                ref _cameraIntroButton, ref _cameraIntroLabel, listObjects, listVisualRoot.transform);

            // Create Transition Overlay button using helper method
            CreateVRSubmenuButton("VRTransitionOverlayButton", CycleTransitionOverlay, FormatTransitionOverlayLabel(Plugin.TransitionOverlay.Value),
                ref _transitionOverlayButton, ref _transitionOverlayLabel, listObjects, listVisualRoot.transform);

            // Call DoLayout() to reposition all buttons
            EnsureReflectionCache();
            if (_cachedUIListDoLayoutMethod != null)
            {
                _cachedUIListDoLayoutMethod.Invoke(uiList, null);
            }

            // Force layout rebuild
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(listVisualRoot.transform as RectTransform);

            _panelOpen = true;
            _vrSettingsDirty = false;

            Type uiListType = uiList.GetType();
            // CRITICAL FIX: Reset UIList's internal selection index to 0 so World Scale is highlighted first
            // Try multiple possible field names for the selection index (including base types)
            string[] selectedIndexFieldNames = new string[] { "SelectedIndex", "CurrentIndex", "_selectedIndex", "_currentIndex", "m_SelectedIndex", "selectedIndex", "currentIndex" };
            bool indexReset = false;

            // Fast path: cached handles for the common member names.
            EnsureReflectionCache();
            if (_cachedUIListSelectedIndexField != null)
            {
                _cachedUIListSelectedIndexField.SetValue(uiList, 0);
                indexReset = true;
            }
            else if (_cachedUIListCurrentIndexField != null)
            {
                _cachedUIListCurrentIndexField.SetValue(uiList, 0);
                indexReset = true;
            }
            else if (_cachedUIListSelectionIndexProp != null && _cachedUIListSelectionIndexProp.CanWrite)
            {
                _cachedUIListSelectionIndexProp.SetValue(uiList, 0, null);
                indexReset = true;
            }
            
            if (!indexReset)
            {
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
                EnsureReflectionCache();
                if (_cachedUIButtonOnSelectMethod != null)
                {
                    InvokeUIButtonMethod(_worldScaleButton, _cachedUIButtonOnSelectMethod, null);
                }

                // Also try setting Selected property to true
                SetUIButtonSelected(_worldScaleButton, true);

                // Also try SetHighlighted method if it exists
                if (_cachedUIButtonSetHighlightedMethod != null)
                {
                    InvokeUIButtonMethod(_worldScaleButton, _cachedUIButtonSetHighlightedMethod, new object[] { true });
                }
            }
        }

        /// <summary>
        /// Shared helper to check if a text component matches header patterns and disable I2.Loc components.
        /// Returns true if the component was processed as a header.
        /// </summary>
        private bool ProcessHeaderComponent(Component textComponent, string text, string parentPath, HashSet<GameObject> seenHeaders, Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController pauseMenuController)
        {
            if (textComponent == null || seenHeaders.Contains(textComponent.gameObject)) return false;
            if (!_panelOpen || _isTearingDown) return false;
            if (!IsComponentInPauseMenuHierarchy(textComponent, pauseMenuController)) return false;

            string lowerText = text != null ? text.Trim().ToLowerInvariant() : "";

            // Check if it matches "main menu" or "pause menu" OR is in a Title/Header path
            bool isMatch = lowerText.Contains("main menu") || lowerText.Contains("pause menu") ||
                           parentPath.IndexOf("/Title", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           parentPath.IndexOf("/Header", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           parentPath.IndexOf("/SubTitle", StringComparison.OrdinalIgnoreCase) >= 0;

            if (!isMatch) return false;

            seenHeaders.Add(textComponent.gameObject);

            // Disable I2.Loc components
            Component[] allComps = textComponent.GetComponents<Component>();
            foreach (Component comp in allComps)
            {
                if (comp == null) continue;
                string compName = comp.GetType().FullName;
                if (compName != null && (compName.Contains("I2.Loc") || compName.Contains("Localization")))
                {
                    Behaviour behaviour = comp as Behaviour;
                    if (behaviour != null)
                    {
                        behaviour.enabled = false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Coroutine that waits 2 frames after FlutterPagesForward.Play() then re-scans for headers
        /// under controllerTransform.root AND UI/UIPawsMenu/Visual/Book (deduplicated).
        /// Collects both TMP_Text and Text headers that match "main menu"/"pause menu" OR sit in visible/sub-menu Title/Header paths.
        /// Re-asserts "VR Options" and disables I2.Loc components on those headers.
        /// </summary>
        private System.Collections.IEnumerator RescanHeadersAfterFlip(Playful.SuperLucky.UI.PauseScreen.UIPauseMenuController pauseMenuController)
        {
            // Wait 2 frames for the page flip animation to complete
            yield return null;
            if (_isTearingDown || !_panelOpen) yield break;
            yield return null;
            if (_isTearingDown || !_panelOpen) yield break;

            // Only ever search inside the active pause menu hierarchy:
            // pauseMenuController.transform.root and the
            // UI/UIPawsMenu/Visual/Book subtree resolved from that root.
            // No GameObject.Find fallback: a scene-wide lookup could return
            // a Book belonging to a different (stale) pause menu instance.
            if (pauseMenuController == null || pauseMenuController.transform == null
                || pauseMenuController.transform.root == null) yield break;

            List<Transform> searchRoots = new List<Transform>();
            searchRoots.Add(pauseMenuController.transform.root);

            Transform bookTransform = pauseMenuController.transform.root.Find("UI/UIPawsMenu/Visual/Book");
            if (bookTransform != null)
            {
                searchRoots.Add(bookTransform);
            }

            // Deduplicate headers by GameObject reference
            HashSet<GameObject> seenHeaders = new HashSet<GameObject>();
            int newHeadersFound = 0;

            foreach (Transform root in searchRoots)
            {
                // Search for TMP_Text components
                TMP_Text[] allTMP = root.GetComponentsInChildren<TMP_Text>(true);
                foreach (TMP_Text tmp in allTMP)
                {
                    if (tmp == null) continue;

                    string text = tmp.text != null ? tmp.text.Trim() : "";
                    string parentPath = GetParentPath(tmp.transform);

                    if (ProcessHeaderComponent(tmp, text, parentPath, seenHeaders, pauseMenuController))
                    {
                        // Check if already in _collectedHeaders
                        bool alreadyCollected = false;
                        foreach (var header in _collectedHeaders)
                        {
                            if (header.tmpText == tmp)
                            {
                                alreadyCollected = true;
                                break;
                            }
                        }

                        if (!alreadyCollected)
                        {
                            HeaderInfo newHeader = new HeaderInfo();
                            newHeader.tmpText = tmp;
                            newHeader.originalText = text;
                            // ProcessHeaderComponent already disabled I2.Loc on this
                            // GameObject; collect the same set for restore.
                            CollectHeaderILocComponents(newHeader, tmp);

                            _collectedHeaders.Add(newHeader);
                            newHeadersFound++;
                        }

                        // Re-assert "VR Options"
                        if (tmp.text != "VR Options")
                        {
                            tmp.text = "VR Options";
                            tmp.ForceMeshUpdate();
                        }
                    }
                }

                // Search for legacy Text components
                Text[] allText = root.GetComponentsInChildren<Text>(true);
                foreach (Text txt in allText)
                {
                    if (txt == null) continue;

                    string text = txt.text != null ? txt.text.Trim() : "";
                    string parentPath = GetParentPath(txt.transform);

                    if (ProcessHeaderComponent(txt, text, parentPath, seenHeaders, pauseMenuController))
                    {
                        // Track legacy Text headers so RestorePauseMenuTitle()
                        // restores their original text and re-enables I2.Loc.
                        bool alreadyCollected = false;
                        foreach (var header in _collectedHeaders)
                        {
                            if (header.uiText == txt)
                            {
                                alreadyCollected = true;
                                break;
                            }
                        }
                        if (!alreadyCollected)
                        {
                            HeaderInfo newHeader = new HeaderInfo();
                            newHeader.uiText = txt;
                            newHeader.originalText = text;
                            CollectHeaderILocComponents(newHeader, txt);
                            _collectedHeaders.Add(newHeader);
                            newHeadersFound++;
                        }

                        // Re-assert "VR Options"
                        if (txt.text != "VR Options")
                        {
                            txt.text = "VR Options";
                        }
                    }
                }
            }
        }

        private static string GetGameObjectPath(GameObject go)
        {
            if (go == null) return "<null>";
            string path = go.name;
            Transform parent = go.transform.parent;
            while (parent != null)
            {
                path = parent.name + "/" + path;
                parent = parent.parent;
            }
            return path;
        }

        private static bool IsLocalizationOrBindingComponent(Component comp)
        {
            if (comp == null) return false;
            Type t = comp.GetType();
            string fullName = t.FullName;
            if (fullName != null && fullName.StartsWith("I2.Loc", StringComparison.Ordinal)) return false;
            if (t.IsSubclassOf(typeof(MonoBehaviour)))
            {
                string name = t.Name;
                if (name.IndexOf("Localize", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("Localization", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("TextBinding", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("BindText", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("TextBinder", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("Localized", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
                foreach (PropertyInfo p in t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (p.Name.IndexOf("Term", StringComparison.OrdinalIgnoreCase) >= 0
                        || p.Name.IndexOf("LocalizationKey", StringComparison.OrdinalIgnoreCase) >= 0
                        || p.Name.IndexOf("LocalizedText", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (f.Name.IndexOf("Term", StringComparison.OrdinalIgnoreCase) >= 0
                        || f.Name.IndexOf("LocalizationKey", StringComparison.OrdinalIgnoreCase) >= 0
                        || f.Name.IndexOf("LocalizedText", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void SetAllLabelTexts(UIButton btn, string labelText, ref TMP_Text labelFieldRef)
        {
            bool anyTmp = false;
            foreach (TMP_Text tmp in btn.GetComponentsInChildren<TMP_Text>(true))
            {
                if (tmp == null) continue;
                if (tmp.text != labelText)
                {
                    tmp.text = labelText;
                    tmp.ForceMeshUpdate();
                }
                if (!anyTmp) { labelFieldRef = tmp; anyTmp = true; }
            }
            foreach (Text txt in btn.GetComponentsInChildren<Text>(true))
            {
                if (txt == null) continue;
                if (txt.text != labelText) txt.text = labelText;
            }
        }

        /// <summary>
        /// Helper method to create a VR sub-menu button by cloning the VR Options button template.
        /// This deduplicates the common button creation pattern used for all 9 VR settings buttons.
        /// </summary>
        /// <param name="buttonName">The name to assign to the cloned button GameObject</param>
        /// <param name="onClickAction">The action to invoke when the button is clicked</param>
        /// <param name="labelText">The initial label text to display on the button</param>
        /// <param name="buttonFieldRef">Reference to the UIButton field to store the created button</param>
        /// <param name="labelFieldRef">Reference to the TextMeshPro field to store the button's label</param>
        /// <param name="listObjects">The UIList.ListObjects collection to add the button to</param>
        /// <param name="listVisualRoot">The parent transform for the cloned button</param>
        /// <returns>The created UIButton instance</returns>
        private UIButton CreateVRSubmenuButton(string buttonName, Action onClickAction, string labelText,
            ref UIButton buttonFieldRef, ref TMP_Text labelFieldRef, List<GameObject> listObjects, Transform listVisualRoot)
        {
            // Clone the VR Options button as template
            UIButton btn = Instantiate(_vrOptionsButton, listVisualRoot);
            btn.name = buttonName;
            btn.gameObject.SetActive(true);

            // One-shot diagnostic dump for the first sub-menu button only.
            EnsureReflectionCache();

            // Clear I2.Loc components to prevent localization overrides
            var allComponents = btn.GetComponentsInChildren<Component>(true);
            foreach (var comp in allComponents)
            {
                if (comp != null && comp.GetType().FullName != null && comp.GetType().FullName.StartsWith("I2.Loc"))
                {
                    Destroy(comp);
                }
            }

            // Disable any non-I2.Loc localization/text-binding MonoBehaviours on
            // the clone so they cannot overwrite labelText after it is set.
            foreach (Component comp in btn.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                MonoBehaviour mb = comp as MonoBehaviour;
                if (mb == null || !mb.enabled) continue;
                if (IsLocalizationOrBindingComponent(comp))
                {
                    mb.enabled = false;
                    Plugin.Log.LogInfo("[NSLTVR] CreateVRSubmenuButton '" + buttonName + "': disabled localization/binding component " + comp.GetType().FullName + " on '" + GetGameObjectPath(comp.gameObject) + "'");
                }
            }
            
            // Neutralize cloned VRButtonLabelKeeper(s) immediately. Destroy() is
            // deferred to end-of-frame, so a still-enabled clone (TargetLabel
            // "VR Options") would run LateUpdate() after the new keeper and
            // clobber this button's distinct label. Disable every clone now,
            // keep the first root keeper for reuse, and destroy the rest.
            var labelKeepers = btn.GetComponentsInChildren<VRButtonLabelKeeper>(true);
            // Prefer a keeper on the button root; otherwise reuse the first
            // keeper found (a child keeper still enforces via its own
            // GetComponentsInChildren, so it is safe to retarget).
            VRButtonLabelKeeper reusedKeeper = null;
            foreach (var keeper in labelKeepers)
            {
                if (keeper != null && keeper.gameObject == btn.gameObject)
                {
                    reusedKeeper = keeper;
                    break;
                }
            }
            if (reusedKeeper == null && labelKeepers.Length > 0)
            {
                reusedKeeper = labelKeepers[0];
            }
            foreach (var keeper in labelKeepers)
            {
                if (keeper == null) continue;
                keeper.enabled = false;
                if (keeper != reusedKeeper)
                {
                    Destroy(keeper);
                }
            }
            
            // Set up onClick listener
            Button unityBtn = btn.GetComponent<Button>();
            if (unityBtn != null)
            {
                unityBtn.onClick.RemoveAllListeners();
                unityBtn.onClick.AddListener(() => onClickAction());
            }

            // Update label on ALL matching label components on the clone, not
            // only the cached _buttonLabel field, so a second TMP_Text/Text
            // (e.g. a highlight/selected label) cannot keep showing "VR Options".
            EnsureReflectionCache();
            if (_cachedButtonLabelField != null)
            {
                TMP_Text cachedLabel = _cachedButtonLabelField.GetValue(btn) as TMP_Text;
                if (cachedLabel != null)
                {
                    labelFieldRef = cachedLabel;
                    if (cachedLabel.text != labelText)
                    {
                        cachedLabel.text = labelText;
                        cachedLabel.ForceMeshUpdate();
                    }
                }
            }
            SetAllLabelTexts(btn, labelText, ref labelFieldRef);

            // Reuse the (now disabled) cloned keeper with its own distinct
            // TargetLabel instead of adding a second keeper; only add one if
            // the template had none. Re-enabling fires OnEnable -> EnforceLabel
            // with the correct label, and no stale "VR Options" keeper remains.
            VRButtonLabelKeeper newKeeper = reusedKeeper;
            if (newKeeper == null)
            {
                newKeeper = btn.gameObject.AddComponent<VRButtonLabelKeeper>();
            }
            newKeeper.TargetLabel = labelText;
            newKeeper.enabled = true;
            Plugin.Log.LogInfo("[NSLTVR] CreateVRSubmenuButton '" + buttonName + "': keeper TargetLabel='" + newKeeper.TargetLabel + "' (reused=" + (reusedKeeper != null) + ")");

            // Insert into UIList and track the button
            listObjects.Add(btn.gameObject);
            _vrSubmenuButtons.Add(btn);
            buttonFieldRef = btn;

            return btn;
        }

        /// <summary>
        /// Closes the VR Options sub-menu and restores original pause menu buttons.
        /// </summary>
        internal void CloseVRPanel()
        {
            if (!_panelOpen) return;

            // CRITICAL FIX: Set guard flag so VRPauseMenuLifecycleWatcher.OnDisable does NOT clear
            // _originalPauseMenuButtons while we are actively restoring them.
            _isClosingPanel = true;

            // Restore pause menu title to original text
            RestorePauseMenuTitle();

            // Play the backward page flip animation when closing VR Options
            try
            {
                if (_flutterPagesBackward != null)
                {
                    // CRITICAL FIX: Set guard flag to prevent Timeline ActivationMixerPlayable.SettingActive
                    // from triggering OnDisable/OnDestroy that clears _panelOpen before B button can be processed.
                    _isTimelineFlipping = true;
                    _flutterPagesBackward.Play();
                    // CRITICAL FIX: Keep _isTimelineFlipping active for the duration of the Timeline animation
                    // by starting a coroutine that clears the flag after the Timeline completes.
                    StartTrackedCoroutine(ClearTimelineFlipFlagAfterDelay(_flutterPagesBackward));
                }
                else
                {
                    Plugin.Log.LogWarning("[NSLTVR] CloseVRPanel: FlutterPagesBackward PlayableDirector not found");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[NSLTVR] CloseVRPanel: Error playing backward timeline: " + ex.Message);
                _isTimelineFlipping = false;
            }

            try
            {
                // Cache the back button's SFXOnClick event for Wwise click sound when closing
                if (_backSfxEvent == null)
                {
                    var pauseMenuControllerForBack = GetCachedPauseMenuController();
                    if (pauseMenuControllerForBack != null)
                    {
                        EnsureReflectionCache();
                        UIList uiList = GetCachedUIList(pauseMenuControllerForBack);
                        if (uiList != null)
                        {
                            // Try to find NavBackAction button and cache its SFXOnClick
                            UIButton backButton = null;
                            if (_cachedUIListNavBackActionProp != null)
                            {
                                backButton = _cachedUIListNavBackActionProp.GetValue(uiList, null) as UIButton;
                            }
                            else if (_cachedUIListNavBackActionField != null)
                            {
                                backButton = _cachedUIListNavBackActionField.GetValue(uiList) as UIButton;
                            }
                            if (backButton != null && _cachedSfxOnClickField != null)
                            {
                                _backSfxEvent = _cachedSfxOnClickField.GetValue(backButton) as string;
                            }
                        }
                    }
                }

                // Play the back button click sound when closing VR Options sub-menu
                PlayUISound(_backSfxEvent ?? _clickSfxEvent, null);

                // Save config changes only when a Cycle* actually changed a value
                // during this panel session (avoids redundant disk writes on
                // open-then-close-without-changes, incl. auto-close paths).
                if (_vrSettingsDirty)
                {
                    _vrSettingsDirty = false;
                    Plugin.SaveConfig();
                }

                var pauseMenuController = GetCachedPauseMenuController();
                if (pauseMenuController != null)
                {
                    EnsureReflectionCache();
                    UIList uiList = GetCachedUIList(pauseMenuController);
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
                            EnsureReflectionCache();
                            if (_cachedUIListDoLayoutMethod != null)
                            {
                                _cachedUIListDoLayoutMethod.Invoke(uiList, null);
                            }

                            // CRITICAL FIX: Reset UIList selection index to VR Options button and highlight it.
                            // Find the actual index of _vrOptionsButton in the restored list to handle shifted indices.
                            try
                            {
                                int vrOptionsIndex = -1;
                                if (_vrOptionsButton != null)
                                {
                                    List<GameObject> restoredList = uiList.ListObjects;
                                    for (int i = 0; i < restoredList.Count; i++)
                                    {
                                        if (restoredList[i] == _vrOptionsButton.gameObject)
                                        {
                                            vrOptionsIndex = i;
                                            break;
                                        }
                                    }
                                }
                                
                                // Fallback to index 2 if not found (original position)
                                if (vrOptionsIndex < 0) vrOptionsIndex = 2;

                                // Use shared helper for consistent field/property access
                                SetUIListSelectionIndexShared(uiList, vrOptionsIndex);

                                if (_cachedUIListSetSelectionMethod != null)
                                {
                                    ParameterInfo[] sp = _cachedUIListSetSelectionMethod.GetParameters();
                                    if (sp.Length == 1 && sp[0].ParameterType == typeof(int))
                                    {
                                        _cachedUIListSetSelectionMethod.Invoke(uiList, new object[] { vrOptionsIndex });
                                    }
                                }

                                if (_cachedUIListRefreshHighlightMethod != null)
                                {
                                    _cachedUIListRefreshHighlightMethod.Invoke(uiList, null);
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
                            GameObject listVisualRoot = GetCachedListVisualRoot(pauseMenuController);
                            if (listVisualRoot != null)
                            {
                                Canvas.ForceUpdateCanvases();
                                LayoutRebuilder.ForceRebuildLayoutImmediate(listVisualRoot.transform as RectTransform);
                            }
                        }
                    }

                _panelOpen = false;

                // CRITICAL FIX: Set suppress back frames to prevent native B/Back handler from also triggering resume/close
                // Increased to 12 frames to ensure B button release is detected before allowing native close/resume
                _suppressBackFrames = 12;

                // Return focus to VR Options button and re-select it in the UIList
                if (_vrOptionsButton != null && EventSystem.current != null)
                {
                    EventSystem.current.SetSelectedGameObject(_vrOptionsButton.gameObject);
                    
                    // Also call UIButton's select/highlight method if available
                    EnsureReflectionCache();
                    if (_cachedUIButtonOnSelectMethod != null)
                    {
                        InvokeUIButtonMethod(_vrOptionsButton, _cachedUIButtonOnSelectMethod, null);
                    }

                    // Also try setting Selected property to true
                    SetUIButtonSelected(_vrOptionsButton, true);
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
        /// Restores all collected pause menu headers to their original text and re-enables I2.Loc if it was disabled.
        /// </summary>
        internal void RestorePauseMenuTitle()
        {
            try
            {
                // Restore ALL collected headers (skip entries whose text components are both null).
                // Deliberately not guarded on !_panelOpen: the lifecycle watcher sets
                // _panelOpen = false before calling this, and restore is teardown-safe cleanup.
                for (int i = _collectedHeaders.Count - 1; i >= 0; i--)
                {
                    var header = _collectedHeaders[i];
                    if (header.tmpText == null && header.uiText == null)
                    {
                        _collectedHeaders.RemoveAt(i);
                        continue;
                    }

                    if (header.tmpText != null && header.originalText != null && header.tmpText.text != header.originalText)
                    {
                        header.tmpText.text = header.originalText;
                        header.tmpText.ForceMeshUpdate();
                    }

                    if (header.uiText != null && header.originalText != null && header.uiText.text != header.originalText)
                    {
                        header.uiText.text = header.originalText;
                    }

                    // Re-enable ALL I2.Loc components on this header
                    ReEnableHeaderILocComponents(header);
                }
                
                // Clear cached references
                _collectedHeaders.Clear();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[NSLTVR] RestorePauseMenuTitle: Error restoring title: " + ex.Message);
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
                bool bButtonHeld = VRControllers.Right.Connected && VRControllers.Right.B;
                if (!bButtonHeld && _savedNavBackActionGO != null)
                {
                    _savedNavBackActionGO.SetActive(true);
                    _savedNavBackActionGO = null;
                }
            }
        }

        // Shared helpers for the 9 Cycle* methods: advance to the next preset
        // (wrapping), refresh the button label, and mark the session dirty.
        // Float presets use nearest-value matching (config may hold a value
        // between presets); enum/string presets use exact (case-insensitive
        // for strings) matching with a default index for unrecognized values.
        private static int NextPresetIndexFloat(float[] presets, float current)
        {
            int closestIndex = 0;
            float minDiff = float.MaxValue;
            for (int i = 0; i < presets.Length; i++)
            {
                float diff = Mathf.Abs(presets[i] - current);
                if (diff < minDiff) { minDiff = diff; closestIndex = i; }
            }
            return (closestIndex + 1) % presets.Length;
        }

        private static int NextPresetIndexEnum<T>(T[] presets, T current, int defaultIndex) where T : struct
        {
            int closestIndex = defaultIndex;
            for (int i = 0; i < presets.Length; i++)
            {
                if (EqualityComparer<T>.Default.Equals(presets[i], current)) { closestIndex = i; break; }
            }
            return (closestIndex + 1) % presets.Length;
        }

        private static int NextPresetIndexString(string[] presets, string current, int defaultIndex)
        {
            int closestIndex = defaultIndex;
            for (int i = 0; i < presets.Length; i++)
            {
                if (string.Equals(presets[i], current, StringComparison.OrdinalIgnoreCase)) { closestIndex = i; break; }
            }
            return (closestIndex + 1) % presets.Length;
        }

        // Single keeper-retrieval path for all label updates: retarget EVERY
        // keeper in the button subtree (root or nested child), so a keeper
        // attached to a child object is never missed. CreateVRSubmenuButton
        // is the only attach path and already collapses clones to one keeper;
        // this helper is the only update path.
        private static void SetAllLabelKeepers(UIButton button, string newLabel)
        {
            if (button == null) return;
            var keepers = button.GetComponentsInChildren<VRButtonLabelKeeper>(true);
            for (int i = 0; i < keepers.Length; i++)
                if (keepers[i] != null) keepers[i].TargetLabel = newLabel;
        }

        private void UpdateCycleLabel(UIButton button, string newLabel, ref TMP_Text labelFieldRef)
        {
            if (button == null) return;
            SetAllLabelKeepers(button, newLabel);
            SetAllLabelTexts(button, newLabel, ref labelFieldRef);
        }

        private void MarkVRSettingChanged(string settingName, object newValue)
        {
            _vrSettingsDirty = true;
            OnVRSettingChanged(settingName, newValue);
        }

        /// <summary>
        /// Cycles the World Scale value forward through presets and updates the label.
        /// </summary>
        internal void CycleWorldScale()
        {
            _currentWorldScalePresetIndex = NextPresetIndexFloat(worldScalePresets, Plugin.WorldScale.Value);
            float newValue = worldScalePresets[_currentWorldScalePresetIndex];
            Plugin.WorldScale.Value = newValue;
            UpdateCycleLabel(_worldScaleButton, FormatWorldScaleLabel(newValue), ref _worldScaleLabel);
            MarkVRSettingChanged("World Scale", newValue);
        }

        /// <summary>
        /// Cycles the Camera Mode value forward through presets and updates the label.
        /// </summary>
        internal void CycleCameraMode()
        {
            _currentCameraModePresetIndex = NextPresetIndexEnum(cameraModePresets, Plugin.YawMode.Value, 0);
            YawFollowMode newValue = cameraModePresets[_currentCameraModePresetIndex];
            Plugin.YawMode.Value = newValue;
            UpdateCycleLabel(_cameraModeButton, FormatCameraModeLabel(newValue), ref _cameraModeLabel);
            MarkVRSettingChanged("Camera Mode", newValue.ToString());
        }

        /// <summary>
        /// Cycles the Snap Angle value forward through presets and updates the label.
        /// </summary>
        internal void CycleSnapAngle()
        {
            _currentSnapAnglePresetIndex = NextPresetIndexFloat(snapAnglePresets, Plugin.SnapAngle.Value);
            float newValue = snapAnglePresets[_currentSnapAnglePresetIndex];
            Plugin.SnapAngle.Value = newValue;
            UpdateCycleLabel(_snapAngleButton, FormatSnapAngleLabel(newValue), ref _snapAngleLabel);
            MarkVRSettingChanged("Snap Angle", newValue.ToString());
        }

        /// <summary>
        /// Cycles the Desktop View value forward through presets and updates the label.
        /// </summary>
        internal void CycleDesktopView()
        {
            _currentDesktopViewPresetIndex = NextPresetIndexEnum(desktopViewPresets, Plugin.DesktopView.Value, 0);
            DesktopViewMode newValue = desktopViewPresets[_currentDesktopViewPresetIndex];
            Plugin.DesktopView.Value = newValue;
            UpdateCycleLabel(_desktopViewButton, FormatDesktopViewLabel(newValue), ref _desktopViewLabel);
            MarkVRSettingChanged("Desktop View", newValue.ToString());
        }

        /// <summary>
        /// Cycles the Render Scale value forward through presets and updates the label.
        /// </summary>
        internal void CycleRenderScale()
        {
            _currentRenderScalePresetIndex = NextPresetIndexFloat(renderScalePresets, Plugin.EyeResolutionScale.Value);
            float newValue = renderScalePresets[_currentRenderScalePresetIndex];
            Plugin.EyeResolutionScale.Value = newValue;
            UpdateCycleLabel(_renderScaleButton, FormatRenderScaleLabel(newValue), ref _renderScaleLabel);
            MarkVRSettingChanged("Render Scale", newValue.ToString());
        }

        /// <summary>
        /// Cycles the Anti-Aliasing value forward through presets and updates the label.
        /// </summary>
        internal void CycleAntiAliasing()
        {
            _currentAntiAliasingPresetIndex = NextPresetIndexString(antiAliasingPresets, Plugin.EyeAntiAliasing.Value, 2);
            string newValue = antiAliasingPresets[_currentAntiAliasingPresetIndex];
            Plugin.EyeAntiAliasing.Value = newValue;
            UpdateCycleLabel(_antiAliasingButton, FormatAntiAliasingLabel(newValue), ref _antiAliasingLabel);
            MarkVRSettingChanged("Anti-Aliasing", newValue);
        }

        /// <summary>
        /// Cycles the Transition Overlay value forward through presets and updates the label.
        /// </summary>
        internal void CycleTransitionOverlay()
        {
            _currentTransitionOverlayPresetIndex = NextPresetIndexEnum(transitionOverlayPresets, Plugin.TransitionOverlay.Value, 0);
            TransitionOverlayMode newValue = transitionOverlayPresets[_currentTransitionOverlayPresetIndex];
            Plugin.TransitionOverlay.Value = newValue;
            UpdateCycleLabel(_transitionOverlayButton, FormatTransitionOverlayLabel(newValue), ref _transitionOverlayLabel);
            MarkVRSettingChanged("Transition Overlay", newValue.ToString());
        }

        /// <summary>
        /// Cycles the Status HUD value forward through presets and updates the label.
        /// </summary>
        internal void CycleStatusHud()
        {
            _currentStatusHudPresetIndex = NextPresetIndexEnum(statusHudPresets, Plugin.StatusHud.Value, 0);
            StatusHudMode newValue = statusHudPresets[_currentStatusHudPresetIndex];
            Plugin.StatusHud.Value = newValue;
            UpdateCycleLabel(_statusHudButton, FormatStatusHudLabel(newValue), ref _statusHudLabel);
            MarkVRSettingChanged("Status HUD", newValue.ToString());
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
            return string.Format("Snap Angle: {0}\u00B0", Mathf.RoundToInt(angle));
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
        /// Formats the Status HUD label for display on the button.
        /// Example: "Status HUD: Enabled", "Status HUD: Disabled"
        /// </summary>
        private string FormatStatusHudLabel(StatusHudMode mode)
        {
            switch (mode)
            {
                case StatusHudMode.Enabled:
                    return "Status HUD: Enabled";
                case StatusHudMode.Disabled:
                    return "Status HUD: Disabled";
                default:
                    return "Status HUD: Enabled";
            }
        }

        /// <summary>
        /// Cycles the Camera Intro setting through its preset values.
        /// </summary>
        internal void CycleCameraIntro()
        {
            _currentCameraIntroPresetIndex = NextPresetIndexEnum(cameraIntroPresets, Plugin.CameraIntro.Value, 0);
            CameraIntroMode newValue = cameraIntroPresets[_currentCameraIntroPresetIndex];
            Plugin.CameraIntro.Value = newValue;
            UpdateCycleLabel(_cameraIntroButton, FormatCameraIntroLabel(newValue), ref _cameraIntroLabel);
            MarkVRSettingChanged("Camera Intro", newValue.ToString());
        }

        /// <summary>
        /// Formats the Camera Intro label for display on the button.
        /// Example: "Camera Intro: Enabled", "Camera Intro: Disabled"
        /// </summary>
        private string FormatCameraIntroLabel(CameraIntroMode mode)
        {
            switch (mode)
            {
                case CameraIntroMode.Enabled:
                    return "Camera Intro: Enabled";
                case CameraIntroMode.Disabled:
                    return "Camera Intro: Disabled";
                default:
                    return "Camera Intro: Enabled";
            }
        }

        /// <summary>
        /// Updates the World Scale button label with current value and visual bar.
        /// </summary>
        private void UpdateWorldScaleLabel()
        {
            if (_worldScaleLabel != null)
            {
                string newText = FormatWorldScaleLabel(Plugin.WorldScale.Value);
                if (_worldScaleLabel.text != newText)
                {
                    _worldScaleLabel.text = newText;
                    _worldScaleLabel.ForceMeshUpdate();
                }
            }
            // Delegate keeper retargeting to the shared helper so a keeper on
            // a nested child is updated too (root-only GetComponent missed it).
            SetAllLabelKeepers(_worldScaleButton, FormatWorldScaleLabel(Plugin.WorldScale.Value));
        }

        /// <summary>
        /// Handles controller input for VR Options sub-menu (B button, stick left/right, A button).
        /// Called from Update() postfix on UIPauseMenuController.
        /// </summary>
        internal void HandleVRSubmenuInput()
        {
            if (!_panelOpen) return;

            // Guard against uninitialized/unconnected controller state: the
            // static Hand structs are zero-initialized, so reads are safe but
            // must not be treated as presses before Poll() has run.
            bool rightConnected = VRControllers.Right.Connected;
            // Check for B button press (right controller) - close sub-menu
            bool bPressed = rightConnected && VRControllers.Right.B;
            
            if (bPressed && !_lastBPressed)
            {
                _lastBPressed = bPressed; // Set before returning to prevent double-processing
                CloseVRPanel();
                return;
            }
            _lastBPressed = bPressed;

            // Check for A button press - cycle the selected VR sub-menu button
            bool aPressed = rightConnected && VRControllers.Right.A;
            if (aPressed && !_lastAPressed)
            {
                // Determine which button is currently selected in UIList
                int selectedIndex = GetUIListSelectedIndex();
                
                // Handle A-button activation for each VR sub-menu button
                switch (selectedIndex)
                {
                    case 0: // World Scale
                        if (_worldScaleButton != null)
                        {
                            CycleWorldScale();
                            PlayButtonClickSound(_worldScaleButton);
                        }
                        break;
                    case 1: // Camera Mode
                        if (_cameraModeButton != null)
                        {
                            CycleCameraMode();
                            PlayButtonClickSound(_cameraModeButton);
                        }
                        break;
                    case 2: // Snap Angle
                        if (_snapAngleButton != null)
                        {
                            CycleSnapAngle();
                            PlayButtonClickSound(_snapAngleButton);
                        }
                        break;
                    case 3: // Desktop View
                        if (_desktopViewButton != null)
                        {
                            CycleDesktopView();
                            PlayButtonClickSound(_desktopViewButton);
                        }
                        break;
                    case 4: // Render Scale
                        if (_renderScaleButton != null)
                        {
                            CycleRenderScale();
                            PlayButtonClickSound(_renderScaleButton);
                        }
                        break;
                    case 5: // Anti-Aliasing
                        if (_antiAliasingButton != null)
                        {
                            CycleAntiAliasing();
                            PlayButtonClickSound(_antiAliasingButton);
                        }
                        break;
                    case 6: // Status HUD
                        if (_statusHudButton != null)
                        {
                            CycleStatusHud();
                            PlayButtonClickSound(_statusHudButton);
                        }
                        break;
                    case 7: // Camera Intro
                        if (_cameraIntroButton != null)
                        {
                            CycleCameraIntro();
                            PlayButtonClickSound(_cameraIntroButton);
                        }
                        break;
                    case 8: // Transition Overlay
                        if (_transitionOverlayButton != null)
                        {
                            CycleTransitionOverlay();
                            PlayButtonClickSound(_transitionOverlayButton);
                        }
                        break;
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
            // Use cached UIList first, fall back to the cached controller lookup if null
            UIList uiList = _cachedUIList;
            if (uiList == null)
            {
                var pauseMenuController = GetCachedPauseMenuController();
                if (pauseMenuController == null) return -1;

                uiList = GetCachedUIList(pauseMenuController);
                if (uiList == null) return -1;
            }

            // Use shared helper for consistent field/property access
            return GetUIListSelectionIndexShared(uiList);
        }

        /// <summary>
        /// Shared helper to set UIList selection index, trying both field and property access for compatibility.
        /// </summary>
        private void SetUIListSelectionIndexShared(UIList uiList, int index)
        {
            if (uiList == null) return;

            EnsureReflectionCache();

            // Try SelectedIndex field first
            if (_cachedUIListSelectedIndexField != null && _cachedUIListSelectedIndexField.FieldType == typeof(int))
            {
                _cachedUIListSelectedIndexField.SetValue(uiList, index);
                return;
            }

            // Try CurrentIndex field
            if (_cachedUIListCurrentIndexField != null && _cachedUIListCurrentIndexField.FieldType == typeof(int))
            {
                _cachedUIListCurrentIndexField.SetValue(uiList, index);
                return;
            }

            // Try SelectionIndex property
            if (_cachedUIListSelectionIndexProp != null && _cachedUIListSelectionIndexProp.CanWrite)
            {
                _cachedUIListSelectionIndexProp.SetValue(uiList, index, null);
                return;
            }
        }

        /// <summary>
        /// Shared helper to get UIList selection index, trying both field and property access for compatibility.
        /// </summary>
        private int GetUIListSelectionIndexShared(UIList uiList)
        {
            if (uiList == null) return -1;

            EnsureReflectionCache();

            // Try SelectedIndex field first
            if (_cachedUIListSelectedIndexField != null)
            {
                object value = _cachedUIListSelectedIndexField.GetValue(uiList);
                if (value is int) return (int)value;
            }

            // Try CurrentIndex field
            if (_cachedUIListCurrentIndexField != null)
            {
                object value = _cachedUIListCurrentIndexField.GetValue(uiList);
                if (value is int) return (int)value;
            }

            // Try SelectionIndex property
            if (_cachedUIListSelectionIndexProp != null && _cachedUIListSelectionIndexProp.CanRead)
            {
                object value = _cachedUIListSelectionIndexProp.GetValue(uiList, null);
                if (value is int) return (int)value;
            }

            return -1;
        }

        /// <summary>
        /// Plays the native button click sound for a UIButton.
        /// </summary>
        private void PlayButtonClickSound(UIButton button)
        {
            PlayCachedClickSound(button);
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

            EnsureVrOptionsLabelCache();

            // Index-based loops: arrays have no enumerator allocation, but
            // foreach over arrays in Unity 2017.4 still boxes the enumerator
            // in some IL paths; index loops are unconditionally allocation-free.
            // Semantics unchanged: every cached component is checked every
            // frame and only written (and ForceMeshUpdate'd) when text differs.
            if (_cachedVrOptionsTexts != null)
            {
                for (int i = 0; i < _cachedVrOptionsTexts.Length; i++)
                {
                    Text txt = _cachedVrOptionsTexts[i];
                    if (txt != null && txt.text != "VR Options")
                    {
                        txt.text = "VR Options";
                    }
                }
            }

            if (_cachedVrOptionsTmps != null)
            {
                for (int i = 0; i < _cachedVrOptionsTmps.Length; i++)
                {
                    TMP_Text tmp = _cachedVrOptionsTmps[i];
                    if (tmp != null && tmp.text != "VR Options")
                    {
                        tmp.text = "VR Options";
                        tmp.ForceMeshUpdate();
                    }
                }
            }

            // _cachedVrOptionsLabel (the _buttonLabel field) is already a member
            // of _cachedVrOptionsTmps (GetComponentsInChildren includes the
            // button's own label child), so the previous separate check was a
            // duplicate write + ForceMeshUpdate on the same component. Only
            // enforce it separately when the array cache is unavailable.
            if (_cachedVrOptionsTmps == null && _cachedVrOptionsLabel != null && _cachedVrOptionsLabel.text != "VR Options")
            {
                _cachedVrOptionsLabel.text = "VR Options";
                _cachedVrOptionsLabel.ForceMeshUpdate();
            }
        }

        /// <summary>
        /// LateUpdate guard that re-asserts "VR Options" on all collected headers and disables I2.Loc components
        /// while the VR panel is open. This prevents the game's localization system or UIPauseMenuController
        /// from resetting the headers back to "Main Menu" after the page flip animation completes.
        /// </summary>
        private void LateUpdate()
        {
            if (!_panelOpen || _isClosingPanel || _isTearingDown || _collectedHeaders.Count == 0) return;

            // Resolve the active pause menu controller once; only touch headers inside its hierarchy.
            var pauseMenuController = GetCachedPauseMenuController();
            if (pauseMenuController == null) return;

            // Guard ALL collected headers (skip and remove entries whose text components are both null)
            for (int i = _collectedHeaders.Count - 1; i >= 0; i--)
            {
                var header = _collectedHeaders[i];
                if (header.tmpText == null && header.uiText == null)
                {
                    _collectedHeaders.RemoveAt(i);
                    continue;
                }

                // Never touch headers outside the active pause menu hierarchy.
                bool inHierarchy = false;
                if (header.tmpText != null && IsComponentInPauseMenuHierarchy(header.tmpText, pauseMenuController)) inHierarchy = true;
                if (header.uiText != null && IsComponentInPauseMenuHierarchy(header.uiText, pauseMenuController)) inHierarchy = true;
                if (!inHierarchy) continue;

                // Re-assert "VR Options" if overwritten
                if (header.tmpText != null && header.tmpText.text != "VR Options")
                {
                    string oldText = header.tmpText.text;
                    header.tmpText.text = "VR Options";
                    header.tmpText.ForceMeshUpdate();
                    Plugin.Log.LogWarning("[NSLTVR] LateUpdate: Header '" + oldText + "' was overwritten to 'VR Options' - re-asserting");
                }

                if (header.uiText != null && header.uiText.text != "VR Options")
                {
                    string oldText = header.uiText.text;
                    header.uiText.text = "VR Options";
                    Plugin.Log.LogWarning("[NSLTVR] LateUpdate: Header '" + oldText + "' was overwritten to 'VR Options' - re-asserting");
                }

                // Ensure I2.Loc components remain disabled
                foreach (var comp in header.iLocComponents)
                {
                    Behaviour behaviour = comp as Behaviour;
                    if (behaviour != null && behaviour.enabled)
                    {
                        behaviour.enabled = false;
                        Plugin.Log.LogWarning("[NSLTVR] LateUpdate: Re-disabled I2.Loc component on header: " + comp.GetType().FullName);
                    }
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

            private class LabelEntry
            {
                // Typed fast paths (no reflection per frame): TMP_Text covers
                // TextMeshPro/TextMeshProUGUI, Text covers UnityEngine.UI.Text.
                public TMP_Text Tmp;
                public Text UiText;
                // Fallback only: resolved once per Type in GetAccessor and stored
                // directly here (no delegate/closure allocations per rebuild).
                // EnforceLabel calls TextProp/ForceMeshMethod directly; the
                // per-frame cost is one PropertyInfo.GetValue/SetValue, same
                // as the previous delegate indirection minus the closure.
                public Component Comp;
                public PropertyInfo TextProp;
                public MethodInfo ForceMeshMethod;
            }

            private class TextAccessor
            {
                public PropertyInfo TextProp;
                public MethodInfo ForceMeshMethod;
            }

            private static Dictionary<Type, TextAccessor> _accessorCache;

            private List<LabelEntry> _entries;
            private HashSet<Component> _seen;
            private int _cachedChildCount = -1;
            private bool _entriesDirty;
            private string _lastLoggedTargetLabel;

            private void OnEnable()
            {
                EnforceLabel();
            }

            private void LateUpdate()
            {
                EnforceLabel();
            }

            private static TextAccessor GetAccessor(Type type)
            {
                if (_accessorCache == null) _accessorCache = new Dictionary<Type, TextAccessor>();
                TextAccessor accessor;
                if (_accessorCache.TryGetValue(type, out accessor)) return accessor;
                PropertyInfo textProp = type.GetProperty("text", BindingFlags.Instance | BindingFlags.Public);
                if (textProp == null || !textProp.CanWrite || textProp.PropertyType != typeof(string))
                {
                    _accessorCache[type] = null;
                    return null;
                }
                accessor = new TextAccessor();
                accessor.TextProp = textProp;
                accessor.ForceMeshMethod = type.GetMethod("ForceMeshUpdate", BindingFlags.Instance | BindingFlags.Public);
                _accessorCache[type] = accessor;
                return accessor;
            }

            private void RebuildEntries()
            {
                // Reuse the list and seen set across rebuilds: childCount changes
                // are rare (clone/attach), so allocating a fresh List/HashSet on
                // every rebuild was pure GC churn on weaker CPUs.
                if (_entries == null) _entries = new List<LabelEntry>();
                else _entries.Clear();
                if (_seen == null) _seen = new HashSet<Component>();
                else _seen.Clear();
                HashSet<Component> seen = _seen;

                // Typed fast paths: TMP_Text covers both TextMeshPro (3D) and
                // TextMeshProUGUI (UI), which is what the pause-menu buttons
                // actually use. No reflection on the per-frame path.
                foreach (TMP_Text tmp in GetComponentsInChildren<TMP_Text>(true))
                {
                    if (tmp == null || !seen.Add(tmp)) continue;
                    LabelEntry entry = new LabelEntry();
                    entry.Tmp = tmp;
                    _entries.Add(entry);
                }

                foreach (Text txt in GetComponentsInChildren<Text>(true))
                {
                    if (txt == null || !seen.Add(txt)) continue;
                    LabelEntry entry = new LabelEntry();
                    entry.UiText = txt;
                    _entries.Add(entry);
                }

                // Fallback: any other component with a settable string "text"
                // property. Reflection is resolved once per Type (static
                // cache) and stored directly on the entry here, so
                // EnforceLabel never touches reflection lookup.
                foreach (Component comp in GetComponentsInChildren<Component>(true))
                {
                    if (comp == null || seen.Contains(comp)) continue;
                    TextAccessor accessor = GetAccessor(comp.GetType());
                    if (accessor == null) continue;
                    seen.Add(comp);
                    LabelEntry entry = new LabelEntry();
                    entry.Comp = comp;
                    entry.TextProp = accessor.TextProp;
                    entry.ForceMeshMethod = accessor.ForceMeshMethod;
                    _entries.Add(entry);
                }
                _cachedChildCount = transform.childCount;
                _entriesDirty = false;
            }

            private void LogEnforcement(Component comp, string currentText)
            {
                if (_lastLoggedTargetLabel != TargetLabel)
                {
                    _lastLoggedTargetLabel = TargetLabel;
                    Plugin.Log.LogInfo("[NSLTVR] VRButtonLabelKeeper on '" + gameObject.name
                        + "' enforcing TargetLabel='" + TargetLabel + "' on "
                        + comp.GetType().FullName + " (was '" + currentText + "')");
                }
            }

            private void EnforceLabel()
            {
                // Only ever enforce this button's own TargetLabel on its own
                // child text components (see RebuildEntries). Never fall back
                // to a shared/default label: a null/empty TargetLabel means
                // this keeper was not configured, so do nothing rather than
                // clobber a distinct sub-menu label with "VR Options".
                if (string.IsNullOrEmpty(TargetLabel)) return;

                if (_entries == null || _entriesDirty || transform.childCount != _cachedChildCount)
                {
                    RebuildEntries();
                }
// Index-based loop: avoids List<T> enumerator allocation per frame.
for (int i = 0; i < _entries.Count; i++)
{
    LabelEntry entry = _entries[i];
    // Typed fast paths first: direct .text access, no reflection.
    if (entry.Tmp != null)
    {
        if (entry.Tmp.text != null && entry.Tmp.text != TargetLabel)
        {
            LogEnforcement(entry.Tmp, entry.Tmp.text);
            entry.Tmp.text = TargetLabel;
            entry.Tmp.ForceMeshUpdate();
        }
        continue;
    }

    if (entry.UiText != null)
    {
        if (entry.UiText.text != null && entry.UiText.text != TargetLabel)
        {
            LogEnforcement(entry.UiText, entry.UiText.text);
            entry.UiText.text = TargetLabel;
        }
        continue;
    }

    // Fallback: cached PropertyInfo/MethodInfo only (no reflection
    // lookup per frame, no delegate indirection).
    if (entry.Comp == null || entry.TextProp == null)
    {
        _entriesDirty = true;
        continue;
    }
    string currentText = entry.TextProp.GetValue(entry.Comp, null) as string;
    // Unconditionally overwrite any non-null text that is not already
    // the target label. The previous keyword allow-list (Option/Game/
    // World Scale/...) let cloned "Game Options" text survive whenever
    // it did not match a keyword, and let localized variants slip through.
    // The text != TargetLabel check already skips ForceMeshUpdate when
    // the label is unchanged, so this stays cheap per frame.
    if (currentText != null && currentText != TargetLabel)
    {
        LogEnforcement(entry.Comp, currentText);
        entry.TextProp.SetValue(entry.Comp, TargetLabel, null);
        if (entry.ForceMeshMethod != null) entry.ForceMeshMethod.Invoke(entry.Comp, null);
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

                // CRITICAL FIX: Ignore OnDisable during Timeline page-flip animations.
                // The Timeline ActivationMixerPlayable calls GameObject.SetActive(false) which triggers OnDisable,
                // but we want to preserve _panelOpen so B button can still be processed by VRPanelInputHandler.
                if (_isTimelineFlipping)
                {
                    return;
                }

                VRPauseMenuManager manager = VRPauseMenuManager.Instance;
                if (manager != null)
                {
                    // Reached only when !_isClosingPanel && !_isTimelineFlipping
                    // (both early-return above). Never leave _suppressBackFrames
                    // stranded > 0 when the pause controller stops updating, and
                    // do not leave NavBackAction disabled if the menu closes
                    // during suppress frames.
                    manager._suppressBackFrames = 0;
                    if (manager._savedNavBackActionGO != null)
                    {
                        manager._savedNavBackActionGO.SetActive(true);
                        manager._savedNavBackActionGO = null;
                    }

                    if (manager._panelOpen)
                    {
                        manager._panelOpen = false;
                        manager._vrSubmenuButtons.Clear();
                        // CRITICAL FIX: Do NOT clear _originalPauseMenuButtons here - only clear in InjectVRButton()

                        // Restore pause menu title to original text
                        manager.RestorePauseMenuTitle();
                    }
                }
            }

            private void OnDestroy()
            {
                // CRITICAL FIX: Do NOT clear _originalPauseMenuButtons while CloseVRPanel() is actively running.
                if (_isClosingPanel) return;

                // CRITICAL FIX: Ignore OnDestroy during Timeline page-flip animations.
                // The Timeline ActivationMixerPlayable may destroy GameObjects during transitions,
                // but we want to preserve _panelOpen so B button can still be processed.
                if (_isTimelineFlipping)
                {
                    return;
                }

                VRPauseMenuManager manager = VRPauseMenuManager.Instance;
                if (manager != null && manager._panelOpen)
                {
                    manager._panelOpen = false;
                    manager._vrSubmenuButtons.Clear();
                    // CRITICAL FIX: Do NOT clear _originalPauseMenuButtons here - only clear in InjectVRButton()

                    // Restore pause menu title to original text
                    manager.RestorePauseMenuTitle();
                }

                // Always clear scene references on destroy (regardless of _panelOpen):
                // a destroyed watcher means the pause-menu GameObject is gone, so
                // cached controller/button/list references are stale even when the
                // panel was already closed. The _isClosingPanel/_isTimelineFlipping
                // guards above still protect the active close/flip flows.
                if (manager != null)
                {
                    manager.ClearSceneReferences();
                }
            }
        }

        /// <summary>
        /// Coroutine that clears the _isTimelineFlipping guard flag after a delay.
        /// This keeps the flag active for the entire duration of the page-flip animation, preventing
        /// VRPauseMenuLifecycleWatcher.OnDisable from clearing _panelOpen during the async Timeline playback.
        /// </summary>
        private System.Collections.IEnumerator ClearTimelineFlipFlagAfterDelay(UnityEngine.Playables.PlayableDirector director)
        {
            // Wait until the page-flip Timeline actually stops playing instead of a blind
            // fixed delay. Use Time.unscaledTime for the safety timeout so the wait still
            // progresses while paused (Time.timeScale == 0).
            float deadline = Time.unscaledTime + 2.0f;
            while (director != null && director.state == UnityEngine.Playables.PlayState.Playing && Time.unscaledTime < deadline)
            {
                if (_isTearingDown) yield break;
                yield return null;
            }

            // If teardown stopped tracking us, do not clear the flag on a stale
            // session; ClearSceneReferences() already reset the scene state.
            if (_isTearingDown) yield break;

            // Clear the guard flag now that the Timeline has completed (or timed out)
            _isTimelineFlipping = false;
        }

        /// <summary>
        /// Helper method to get the full parent path of a Transform for diagnostic logging.
        /// </summary>
        private static string GetParentPath(Transform t)
        {
            if (t == null) return "(null)";
            string path = t.name;
            Transform parent = t.parent;
            while (parent != null)
            {
                path = parent.name + "/" + path;
                parent = parent.parent;
            }
            return path;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            ClearSceneReferences();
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
                
                // Block OnRootMenuButtonSelected during VR sub-menu / suppress frames (but allow R3 to exit)
                if (manager != null && (manager._panelOpen || manager._suppressBackFrames > 0) && !(VRControllers.Right.Connected && VRControllers.Right.StickClick))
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
                    // Check if this button is one of our 9 VR sub-menu buttons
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
                    // Play native click sound/feedback if available (cached lookup)
                    VRPauseMenuManager.PlayCachedClickSound(clickedButton);
                    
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
    /// CRITICAL: Also blocks the 9 VR sub-menu buttons to prevent native actions.
    /// </summary>
    [HarmonyPatch(typeof(UIButton), "OnClick")]
    internal static class Patch_UIButton_OnClick
    {
        private static bool Prefix(UIButton __instance)
        {
            try
            {
                VRPauseMenuManager manager = VRPauseMenuManager.Instance;
                
                // Guard against null manager before calling Cycle*() methods
                if (manager == null) return true;
                
                // Check if this is the World Scale button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRWorldScaleButton")
                {
                    manager.CycleWorldScale();
                    VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                    return false; // Block native UIButton.OnClick() to prevent double-cycling
                }
                
                // Check if this is the Camera Mode button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRCameraModeButton")
                {
                    manager.CycleCameraMode();
                    VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                    return false; // Block native UIButton.OnClick() to prevent double-cycling
                }
                
                // Check if this is the Snap Angle button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRSnapAngleButton")
                {
                    manager.CycleSnapAngle();
                    VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                    return false; // Block native UIButton.OnClick() to prevent double-cycling
                }
                
                // Check if this is the Desktop View button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRDesktopViewButton")
                {
                    manager.CycleDesktopView();
                    VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                    return false; // Block native UIButton.OnClick() to prevent double-cycling
                }
                
                // Check if this is the Render Scale button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRRenderScaleButton")
                {
                    manager.CycleRenderScale();
                    VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                    return false; // Block native UIButton.OnClick() to prevent double-cycling
                }
                
                // Check if this is the Anti-Aliasing button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRAntiAliasingButton")
                {
                    manager.CycleAntiAliasing();
                    VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                    return false; // Block native UIButton.OnClick() to prevent double-cycling
                }
                
                // Check if this is the Transition Overlay button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRTransitionOverlayButton")
                {
                    manager.CycleTransitionOverlay();
                    VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                    return false; // Block native UIButton.OnClick() to prevent double-cycling
                }
                
                // Check if this is the Status HUD button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRStatusHudButton")
                {
                    manager.CycleStatusHud();
                    VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                    return false; // Block native UIButton.OnClick() to prevent double-cycling
                }
                
                // Check if this is the Camera Intro button - handle it specially before generic blocking
                if (__instance.gameObject.name == "VRCameraIntroButton")
                {
                    manager.CycleCameraIntro();
                    VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                    return false; // Block native UIButton.OnClick() to prevent double-cycling
                }
                
                // Block all button clicks when panel is open or during suppress frames (but allow R3 to exit)
                if (manager != null && (manager._panelOpen || manager._suppressBackFrames > 0) && !(VRControllers.Right.Connected && VRControllers.Right.StickClick))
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
                    // Only toggle panel if this is the main VR Options button AND panel is closed
                    if (__instance == manager._vrOptionsButton && !manager._panelOpen)
                    {
                        // CRITICAL: Play click sound BEFORE OpenVRPanel() because it calls SetActive(false) on _vrOptionsButton
                        // which prevents native UIButton.OnClick() from playing SFX
                        VRPauseMenuManager.PlayUISound(VRPauseMenuManager._clickSfxEvent, null);
                        manager.OpenVRPanel();
                        return false; // Block native UIButton.OnClick() to prevent double-firing
                    }
                    
                    // Any sub-menu button that wasn't already handled above returns false
                    if (manager._vrSubmenuButtons.Contains(__instance))
                    {
                        return false;
                    }
                    
                    return true; // Allow original UIButton.OnClick() to run for other VR buttons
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

            // Authoritative close path while the pause controller's Update
            // runs: Escape and B (via HandleVRSubmenuInput) close here.
            // VRPanelInputHandler.Update is only a fallback for frames where
            // this Prefix does not run (e.g. controller disabled); both call
            // CloseVRPanel(), which early-returns when !_panelOpen, so a
            // double close is harmless.
            // CRITICAL FIX: Check for Escape key FIRST before any early returns
            // This ensures Escape always works to close VR panel, even during suppress frames
            bool escapePressed = Input.GetKeyDown(KeyCode.Escape);
            // Single read per frame: VRControllers.Right is a struct copy, so
            // re-reading .StickClick in each guard below would re-copy it.
            // Guard on Connected so a stale/unpolled Hand cannot fake R3.
            bool r3Pressed = VRControllers.Right.Connected && VRControllers.Right.StickClick;

            // CRITICAL FIX: Block native close/resume when suppress frames are active and R3 is not pressed
            // This prevents the pause book from closing immediately after pressing B in VR Options
            // BUT allow Escape to proceed even during suppress frames
            if (manager._suppressBackFrames > 0 && !r3Pressed && !escapePressed)
            {
                return false; // Block native Update() to prevent resume/close, except for Escape
            }

            // CRITICAL FIX: Guarantee HandleVRSubmenuInput() runs when _panelOpen is true (unless R3/StickClick is pressed)
            // If B closes the VR sub-menu, return false from Prefix for that frame to prevent native Update() from acting on the same press
            // BUT allow Escape to close the panel even during suppress frames
            if ((manager._panelOpen || escapePressed) && !r3Pressed)
            {
                bool panelWasOpen = manager._panelOpen;

                // If Escape is pressed and panel is open, close it immediately
                if (escapePressed && panelWasOpen)
                {
                    manager.CloseVRPanel();
                    return false; // Block native Update() to prevent resume/close on the same Escape press
                }

                manager.HandleVRSubmenuInput();

                // If B was pressed and panel is now closed, return false to prevent native Update() from acting on that same press
                // This prevents the pause book from closing/resuming when B is pressed in VR Options sub-menu
                if (panelWasOpen && !manager._panelOpen)
                {
                    return false; // Block native Update() to prevent resume/close on the same B press
                }

                return false; // Block native Update() to prevent resume/close while VR panel is open
            }

            // Allow native Update() to run when panel is closed or R3 is pressed (to close the pause book)
            return true;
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

        // Cached reflection members for InControl input
        private object _cachedActiveDevice;
        private Type _cachedActiveDeviceType;
        private PropertyInfo _cachedActionsProp;
        private object _cachedActions;
        private PropertyInfo _cachedBProp;
        private PropertyInfo _cachedCancelProp;
        private PropertyInfo _cachedWasPressedProp;
        private MethodInfo _cachedWasPressedMethod;
        private PropertyInfo _cachedCancelWasPressedProp;
        private MethodInfo _cachedCancelWasPressedMethod;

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

        private void InvalidateCache()
        {
            _cachedActiveDevice = null;
            _cachedActiveDeviceType = null;
            _cachedActionsProp = null;
            _cachedActions = null;
            _cachedBProp = null;
            _cachedCancelProp = null;
            _cachedWasPressedProp = null;
            _cachedWasPressedMethod = null;
            _cachedCancelWasPressedProp = null;
            _cachedCancelWasPressedMethod = null;
        }

        private bool EnsureCacheValid()
        {
            try
            {
                var activeDevice = InControl.InputManager.ActiveDevice;

                // Fast path: same device and every member already cached.
                // Missing B/Cancel WasPressed members fall through so the
                // slow path below retries caching them.
                if (activeDevice != null && _cachedActiveDevice == activeDevice
                    && _cachedActions != null && _cachedBProp != null && _cachedCancelProp != null
                    && _cachedWasPressedMethod != null && _cachedCancelWasPressedMethod != null)
                {
                    return true;
                }

                // Check if device changed
                Type currentDeviceType = (activeDevice != null) ? activeDevice.GetType() : null;
                if (_cachedActiveDevice != activeDevice || _cachedActiveDeviceType != currentDeviceType)
                {
                    InvalidateCache();
                    _cachedActiveDevice = activeDevice;
                    _cachedActiveDeviceType = currentDeviceType;
                }

                if (activeDevice == null)
                {
                    return false;
                }

                // Cache Actions property if not already cached
                if (_cachedActionsProp == null)
                {
                    _cachedActionsProp = activeDevice.GetType().GetProperty("Actions", BindingFlags.Instance | BindingFlags.Public);
                    if (_cachedActionsProp == null)
                    {
                        return false;
                    }
                }

                // Cache Actions instance if not already cached
                if (_cachedActions == null)
                {
                    _cachedActions = _cachedActionsProp.GetValue(activeDevice, null);
                    if (_cachedActions == null)
                    {
                        return false;
                    }
                }

                Type actionsType = _cachedActions.GetType();

                // Cache B property if not already cached
                if (_cachedBProp == null)
                {
                    _cachedBProp = actionsType.GetProperty("B", BindingFlags.Instance | BindingFlags.Public);
                }

                // Cache Cancel property if not already cached
                if (_cachedCancelProp == null)
                {
                    _cachedCancelProp = actionsType.GetProperty("Cancel", BindingFlags.Instance | BindingFlags.Public);
                }

                // Cache WasPressed property and method for B action if not already cached
                if (_cachedWasPressedProp == null && _cachedBProp != null)
                {
                    object bAction = _cachedBProp.GetValue(_cachedActions, null);
                    if (bAction != null)
                    {
                        _cachedWasPressedProp = bAction.GetType().GetProperty("WasPressed");
                        _cachedWasPressedMethod = (_cachedWasPressedProp != null) ? _cachedWasPressedProp.GetGetMethod() : null;
                    }
                }

                // Cache WasPressed property and method for Cancel action if not already cached
                if (_cachedCancelWasPressedProp == null && _cachedCancelProp != null)
                {
                    object cancelAction = _cachedCancelProp.GetValue(_cachedActions, null);
                    if (cancelAction != null)
                    {
                        _cachedCancelWasPressedProp = cancelAction.GetType().GetProperty("WasPressed");
                        _cachedCancelWasPressedMethod = (_cachedCancelWasPressedProp != null) ? _cachedCancelWasPressedProp.GetGetMethod() : null;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[NSLTVR] VRPanelInputHandler: Error initializing cache: " + ex.Message);
                InvalidateCache();
                return false;
            }
        }

        private void Update()
        {
            // Fallback close path: Patch_UIPauseMenuController_Update.Prefix
            // is authoritative when the pause controller's Update runs; this
            // handler covers frames where it does not (and InControl
            // B/Cancel). CloseVRPanel() is idempotent via !_panelOpen.
            // CRITICAL FIX: Check for Escape key FIRST, before any early returns
            // This ensures Escape always works to close VR panel, even during suppress frames
            bool escapePressed = Input.GetKeyDown(KeyCode.Escape);
            VRPauseMenuManager manager = Manager;
            // Single read per frame: VRControllers.Right is a struct copy, so
            // re-reading .StickClick in each guard below would re-copy it.
            // Guard on Connected so a stale/unpolled Hand cannot fake R3.
            bool r3Pressed = VRControllers.Right.Connected && VRControllers.Right.StickClick;

            // Auto-close cleanup must run BEFORE the _panelOpen/_suppressBackFrames
            // early return below: if the pause controller was destroyed while the
            // panel was open (or during suppress frames), the early return would
            // otherwise skip this check forever and leave _panelOpen stuck.
            // CRITICAL FIX: Auto-close only if UIPauseMenuController is destroyed (null), NOT when disabled
            // We now hide only the UIList, not the entire controller, so checking activeInHierarchy would cause false auto-close
            if (_pauseMenuController == null)
            {
                if (manager != null && manager._panelOpen)
                {
                    manager.CloseVRPanel();
                    return;
                }
            }

            // CRITICAL FIX: Block/intercept the specific native back/cancel/close/unpause caller (or InControl Cancel/Back consumption)
            // ONLY while _panelOpen || _suppressBackFrames > 0, while still allowing R3 (StickClick) to close the pause book
            // BUT allow Escape to proceed even during suppress frames
            if (manager != null && (manager._panelOpen || manager._suppressBackFrames > 0))
            {
                // Only allow R3 (StickClick) or Escape to proceed - block all other input including B and Cancel
                if (!r3Pressed && !escapePressed)
                {
                    return; // Block all input while panel is open or suppress frames are active, except R3 and Escape
                }
            }

            // Handle Escape key (keyboard fallback) - always process if pressed
            if (escapePressed)
            {
                if (manager != null && manager._panelOpen)
                {
                    manager.CloseVRPanel();
                }
                return;
            }

            // Check for controller B button / Cancel via InControl using cached reflection
            try
            {
                if (!EnsureCacheValid())
                {
                    // CRITICAL FIX: Don't early return if cache is invalid - continue to auto-close check
                    // This prevents trapping B/Escape state when reflection cache fails
                }
                else
                {
                    // Check B button action using cached members. Test the
                    // WasPressed method first so a missing method skips the
                    // B property GetValue entirely.
                    if (_cachedWasPressedMethod != null && _cachedBProp != null && _cachedActions != null)
                    {
                        object bAction = _cachedBProp.GetValue(_cachedActions, null);
                        if (bAction != null)
                        {
                            bool wasPressed = (bool)_cachedWasPressedMethod.Invoke(bAction, null);
                            if (wasPressed)
                            {
                                // CRITICAL FIX: Only close VR panel if it's open, otherwise let native handler process
                                if (manager != null && manager._panelOpen)
                                {
                                    manager.CloseVRPanel();
                                }
                                return;
                            }
                        }
                    }

                    // Check Cancel action as fallback using cached members
                    if (_cachedCancelWasPressedMethod != null && _cachedCancelProp != null && _cachedActions != null)
                    {
                        object cancelAction = _cachedCancelProp.GetValue(_cachedActions, null);
                        if (cancelAction != null)
                        {
                            bool wasPressed = (bool)_cachedCancelWasPressedMethod.Invoke(cancelAction, null);
                            if (wasPressed)
                            {
                                // CRITICAL FIX: Only close VR panel if it's open, otherwise let native handler process
                                if (manager != null && manager._panelOpen)
                                {
                                    manager.CloseVRPanel();
                                }
                                return;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[NSLTVR] VRPanelInputHandler: Error checking controller input: " + ex.Message);
                InvalidateCache();
            }

            // Null-controller auto-close is handled at the top of Update() so it
            // is not skipped by the _panelOpen/_suppressBackFrames early return.
        }

        private void OnDestroy()
        {
            InvalidateCache();
            _pauseMenuController = null;
            Manager = null;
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

            // Block PlayableDirector.Play only while the VR panel is open (and
            // the R3 StickClick bypass is not held). Do NOT block during
            // _suppressBackFrames after the panel is already closed: those
            // frames exist only to swallow the closing B press, and blocking
            // here stranded the level-completion book animation.
            if (manager != null && manager._panelOpen && !(VRControllers.Right.Connected && VRControllers.Right.StickClick))
            {
                // Allow-list: check if this director's GameObject name matches FlutterPages, book/flip/page (case-insensitive).
                // Zero-allocation: IndexOf(OrdinalIgnoreCase) on the original name instead of
                // ToLowerInvariant() + Contains(), which allocated a new string on every blocked Play().
                string goName = __instance != null && __instance.gameObject != null ? __instance.gameObject.name : null;
                bool isAllowed = goName != null &&
                    (goName.IndexOf("flutterpages", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     goName.IndexOf("book", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     goName.IndexOf("flip", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     goName.IndexOf("page", StringComparison.OrdinalIgnoreCase) >= 0);

                if (!isAllowed)
                {
                    // Instrument the block so a still-stuck animation can be
                    // identified by exact GameObject name/path in the log.
                    string goPath = "<null>";
                    if (__instance != null && __instance.gameObject != null)
                    {
                        goPath = __instance.gameObject.name;
                        Transform parent = __instance.gameObject.transform.parent;
                        while (parent != null)
                        {
                            goPath = parent.name + "/" + goPath;
                            parent = parent.parent;
                        }
                    }
                    // Plugin.Log.LogWarning("[VRPauseMenu] Blocking PlayableDirector.Play while VR panel open: '" + goName + "' path='" + goPath + "'");
                    return false; // Prevent original method from running
                }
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
            if (manager != null && (manager._panelOpen || manager._suppressBackFrames > 0) && !(VRControllers.Right.Connected && VRControllers.Right.StickClick))
            {
                return false; // Prevent original method from running
            }
            
            return true; // Allow original method to run normally
        }
    }
}
