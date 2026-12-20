using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public class ArmPanelController : MonoBehaviour
{
    public enum HandSide
    {
        Auto,
        Left,
        Right
    }

    public enum PanelSide
    {
        BackOfHand,
        PalmOfHand
    }

    [Header("Hand Tracking (recommended: left hand for right-handed signing)")]
    [SerializeField] private OVRHand targetHand;
    [SerializeField] private OVRSkeleton targetSkeleton;
    [SerializeField] private HandSide handSide = HandSide.Auto;
    [SerializeField] private PanelSide panelSide = PanelSide.BackOfHand;

    [Header("References")]
    [SerializeField] private Transform head;
    [Tooltip("Canvas (child) that gets shown / hidden.")]
    [SerializeField] private GameObject panel;
    [Tooltip("Optional. Only used if 'Show Debug Text' is enabled.")]
    [SerializeField] private TMP_Text vrDebugText;

    [Header("Cheat Sheet Image")]
    [Tooltip("UI Image inside the panel. If empty, the first Image found under 'Panel' is used.")]
    [SerializeField] private Image cheatSheetImage;
    [Tooltip("Drag here the cheat sheet picture (Texture Type must be 'Sprite (2D and UI)').")]
    [SerializeField] private Sprite cheatSheetSprite;
    [SerializeField] private bool preserveAspect = true;
    [Range(0f, 1f)][SerializeField] private float imageOpacity = 1f;
    [Tooltip("Resize the canvas so it matches the aspect ratio of the picture.")]
    [SerializeField] private bool resizePanelToImage = true;
    [Tooltip("Height of the panel in meters (width is calculated from the picture).")]
    [SerializeField] private float panelHeightMeters = 0.25f;

    [Header("Panel Position (anatomical wrist frame, meters)")]
    [Tooltip("Negative = up the forearm toward the elbow. Positive = toward the fingers.")]
    [SerializeField] private float offsetAlongArm = -0.10f;
    [Tooltip("Distance floating away from the chosen hand surface (prevents clipping).")]
    [SerializeField] private float offsetOutFromSurface = 0.08f;
    [Tooltip("Positive = toward thumb side. Negative = toward pinky side.")]
    [SerializeField] private float offsetSide = 0.0f;
    [Tooltip("Smoothing speed for follow motion. Set to 0 for instant tracking.")]
    [SerializeField] private float smoothSpeed = 18f;

    [Header("Wrist Turn Detection (gesture that shows the panel)")]
    [Range(10f, 120f)][SerializeField] private float showAngle = 45f;
    [Range(15f, 140f)][SerializeField] private float hideAngle = 65f;
    [Range(0f, 1f)][SerializeField] private float holdTime = 0.18f;
    [Range(0.2f, 1.5f)][SerializeField] private float maxDistance = 0.85f;
    [SerializeField] private bool hideWhenHandNotTracked = true;

    [Header("Keyboard Toggle (for testing without VR)")]
    [SerializeField] private bool allowKeyboardToggle = true;
#if ENABLE_INPUT_SYSTEM
    [SerializeField] private Key toggleKey = Key.Tab;
#else
    [SerializeField] private KeyCode toggleKey = KeyCode.Tab;
#endif
    [Tooltip("Distance in front of the head when opened with the keyboard.")]
    [SerializeField] private float keyboardDistance = 0.6f;
    [SerializeField] private float keyboardVerticalOffset = 0f;
    [SerializeField] private float keyboardHorizontalOffset = 0f;

    [Header("Debug")]
    [SerializeField] private bool forceAlwaysVisible = false;
    [SerializeField] private bool debugLogs = true;
    [SerializeField] private bool showDebugText = false;
    [SerializeField] private bool showEditorOnGui = false;
    [SerializeField] private bool drawGizmos = true;

    [Header("LIVE Values (read-only)")]
    [SerializeField] private string liveStatus = "Waiting for tracking";
    [SerializeField] private string liveDetectedSide = "Unknown";
    [SerializeField] private float liveAngle;
    [SerializeField] private float liveDistance;
    [SerializeField] private bool liveVisible;

    private Transform _wrist;
    private Transform _indexBase;
    private Transform _middleBase;
    private Transform _pinkyBase;

    private bool _bonesReady;
    private bool _isLeftHand;
    private bool _warnedInvalidSkeleton;
    private bool _snapNextFrame = true;
    private bool _keyboardShown;
    private float _lookTimer;

    private void Start()
    {
        if (head == null && Camera.main != null)
            head = Camera.main.transform;

        if (targetHand == null && targetSkeleton != null)
            targetHand = targetSkeleton.GetComponent<OVRHand>();

        if (targetSkeleton == null && targetHand != null)
            targetSkeleton = targetHand.GetComponent<OVRSkeleton>();

        if (panel == gameObject)
        {
            Debug.LogError("[ArmPanel] 'Panel' cannot be the same GameObject as ArmPanelController. Assign the child Canvas instead.", this);
            panel = null;
        }

        ApplyImage();

        if (panel != null)
            panel.SetActive(forceAlwaysVisible);

        liveVisible = forceAlwaysVisible;

        if (head == null || panel == null)
            Debug.LogError("[ArmPanel] Assign Head (CenterEyeAnchor) and child Panel.", this);

        if (targetSkeleton == null)
            Debug.LogWarning("[ArmPanel] No Target Skeleton assigned: only the keyboard toggle will work.", this);
    }

    private void LateUpdate()
    {
        if (head == null && Camera.main != null)
            head = Camera.main.transform;

        if (head == null || panel == null) return;

        // ---- Keyboard toggle (works without VR) ----
        if (allowKeyboardToggle && ToggleKeyPressed())
        {
            _keyboardShown = !_keyboardShown;
            _lookTimer = 0f;
            SetVisible(_keyboardShown);
            if (debugLogs)
                Debug.Log($"[ArmPanel] Keyboard toggle -> {(_keyboardShown ? "ON" : "OFF")}", this);
        }

        if (_keyboardShown)
        {
            UpdateKeyboardPanel();
            return;
        }

        // ---- Hand tracking (wrist turn) ----
        if (targetSkeleton == null) return;

        bool tracked = IsHandTracked();
        if (!tracked)
        {
            _lookTimer = 0f;
            liveStatus = "Hand not tracked";
            if (forceAlwaysVisible)
            {
                if (!liveVisible) SetVisible(true);
            }
            else if (hideWhenHandNotTracked && liveVisible)
            {
                SetVisible(false);
            }
            UpdateDebugText();
            return;
        }

        if (!_bonesReady)
        {
            TryCacheBones();
            if (!_bonesReady)
            {
                liveStatus = "Waiting for skeleton bones";
                UpdateDebugText();
                return;
            }
        }

        Vector3 handForward = SafeDir(_wrist.position, _middleBase.position);
        Vector3 across = SafeDir(_pinkyBase.position, _indexBase.position);
        if (handForward.sqrMagnitude < 0.0001f || across.sqrMagnitude < 0.0001f) return;

        Vector3 dorsalNormal = Vector3.Cross(handForward, across).normalized;
        if (!_isLeftHand) dorsalNormal = -dorsalNormal;

        Vector3 faceNormal = panelSide == PanelSide.BackOfHand ? dorsalNormal : -dorsalNormal;

        Vector3 targetPos = _wrist.position
                            + handForward * offsetAlongArm
                            + faceNormal * offsetOutFromSurface
                            + across * offsetSide;

        Vector3 toPanel = targetPos - head.position;
        Quaternion targetRot = toPanel.sqrMagnitude > 0.0001f
            ? Quaternion.LookRotation(toPanel, Vector3.up)
            : transform.rotation;

        Vector3 toHead = head.position - _wrist.position;
        liveDistance = toHead.magnitude;
        liveAngle = Vector3.Angle(faceNormal, SafeDir(_wrist.position, head.position));
        bool close = liveDistance <= maxDistance;

        if (forceAlwaysVisible)
        {
            if (!liveVisible) SetVisible(true);
            liveStatus = "Forced visible";
        }
        else if (!liveVisible)
        {
            if (close && liveAngle < showAngle)
            {
                _lookTimer += Time.deltaTime;
                liveStatus = $"Showing in {Mathf.Max(0f, holdTime - _lookTimer):F2}s";
                if (_lookTimer >= holdTime) SetVisible(true);
            }
            else
            {
                _lookTimer = 0f;
                liveStatus = close ? "Turn wrist toward face" : "Move wrist closer";
            }
        }
        else
        {
            if (!close || liveAngle > hideAngle)
            {
                SetVisible(false);
                liveStatus = "Hidden";
            }
            else
            {
                liveStatus = "Visible";
            }
        }

        ApplyPose(targetPos, targetRot);
        UpdateDebugText();
    }

    // ------------------------------------------------------------------
    // Keyboard mode
    // ------------------------------------------------------------------

    private bool ToggleKeyPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current[toggleKey].wasPressedThisFrame;
#else
        return Input.GetKeyDown(toggleKey);
#endif
    }

    private void UpdateKeyboardPanel()
    {
        Vector3 targetPos = head.position
                            + head.forward * keyboardDistance
                            + head.up * keyboardVerticalOffset
                            + head.right * keyboardHorizontalOffset;

        Vector3 toPanel = targetPos - head.position;
        Quaternion targetRot = toPanel.sqrMagnitude > 0.0001f
            ? Quaternion.LookRotation(toPanel, Vector3.up)
            : transform.rotation;

        liveStatus = "Visible (keyboard)";
        ApplyPose(targetPos, targetRot);
        UpdateDebugText();
    }

    // ------------------------------------------------------------------
    // Image
    // ------------------------------------------------------------------

    [ContextMenu("Apply Image Now")]
    private void ApplyImage()
    {
        if (panel == null) return;

        if (cheatSheetImage == null)
            cheatSheetImage = panel.GetComponentInChildren<Image>(true);

        if (cheatSheetImage == null)
        {
            Debug.LogWarning("[ArmPanel] No UI Image found under the panel. Add one or assign 'Cheat Sheet Image'.", this);
            return;
        }

        if (cheatSheetSprite != null)
            cheatSheetImage.sprite = cheatSheetSprite;

        cheatSheetImage.type = Image.Type.Simple;
        cheatSheetImage.preserveAspect = preserveAspect;
        cheatSheetImage.raycastTarget = false;
        cheatSheetImage.color = new Color(1f, 1f, 1f, imageOpacity);

        // Make the image fill the whole canvas
        RectTransform imgRt = cheatSheetImage.rectTransform;
        imgRt.anchorMin = Vector2.zero;
        imgRt.anchorMax = Vector2.one;
        imgRt.offsetMin = Vector2.zero;
        imgRt.offsetMax = Vector2.zero;

        // Resize the canvas to the aspect ratio of the picture
        Sprite s = cheatSheetImage.sprite;
        RectTransform canvasRt = panel.transform as RectTransform;
        if (resizePanelToImage && s != null && canvasRt != null && s.rect.height > 0f)
        {
            float aspect = s.rect.width / s.rect.height;
            float scale = canvasRt.localScale.y;
            if (scale <= 0.00001f) scale = 0.001f;
            float heightPx = panelHeightMeters / scale;
            canvasRt.sizeDelta = new Vector2(heightPx * aspect, heightPx);
        }
    }

    /// <summary>Change the cheat sheet picture at runtime.</summary>
    public void SetCheatSheet(Sprite sprite)
    {
        cheatSheetSprite = sprite;
        ApplyImage();
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private void ApplyPose(Vector3 targetPos, Quaternion targetRot)
    {
        if (_snapNextFrame || smoothSpeed <= 0f)
        {
            transform.position = targetPos;
            transform.rotation = targetRot;
            _snapNextFrame = false;
        }
        else
        {
            float t = 1f - Mathf.Exp(-smoothSpeed * Time.deltaTime);
            transform.position = Vector3.Lerp(transform.position, targetPos, t);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, t);
        }
    }

    private bool IsHandTracked()
    {
        if (targetSkeleton == null || !targetSkeleton.IsDataValid) return false;
        if (targetHand != null && !targetHand.IsTracked) return false;
        return true;
    }

    private void TryCacheBones()
    {
        if (!targetSkeleton.IsInitialized || targetSkeleton.Bones == null || targetSkeleton.Bones.Count == 0)
            return;

        OVRSkeleton.SkeletonType skelType = targetSkeleton.GetSkeletonType();
        string skelName = skelType.ToString();
        int boneCount = targetSkeleton.Bones.Count;

        if (skelName.Contains("Body") || boneCount > 30)
        {
            if (!_warnedInvalidSkeleton)
            {
                _warnedInvalidSkeleton = true;
                Debug.LogError($"[ArmPanel] Assigned OVRSkeleton is a body skeleton ({skelName}), not a hand.", this);
            }
            return;
        }

        bool isXRHand = boneCount >= 26 || skelName.StartsWith("XRHand");

        foreach (var bone in targetSkeleton.Bones)
        {
            if (bone == null || bone.Transform == null) continue;
            int id = (int)bone.Id;

            if (isXRHand)
            {
                // OpenXR 26-bone skeleton IDs
                switch (id)
                {
                    case 1: _wrist = bone.Transform; break;
                    case 7: _indexBase = bone.Transform; break;
                    case 12: _middleBase = bone.Transform; break;
                    case 22: _pinkyBase = bone.Transform; break;
                }
            }
            else
            {
                // Classic OVR 24-bone skeleton IDs
                switch (id)
                {
                    case 0: _wrist = bone.Transform; break;
                    case 6: _indexBase = bone.Transform; break;
                    case 9: _middleBase = bone.Transform; break;
                    case 16: _pinkyBase = bone.Transform; break;
                }
            }
        }

        if (handSide == HandSide.Left)
        {
            _isLeftHand = true;
        }
        else if (handSide == HandSide.Right)
        {
            _isLeftHand = false;
        }
        else
        {
            string goName = targetSkeleton.gameObject.name;
            if (skelName.IndexOf("Left", StringComparison.OrdinalIgnoreCase) >= 0 ||
                goName.IndexOf("left", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _isLeftHand = true;
            }
            else
            {
                _isLeftHand = false;
            }
        }

        liveDetectedSide = _isLeftHand ? "Left" : "Right";
        _bonesReady = _wrist != null && _indexBase != null && _middleBase != null && _pinkyBase != null;

        if (_bonesReady && debugLogs)
        {
            Debug.Log($"[ArmPanel] Ready ({liveDetectedSide} hand, {skelName}, {boneCount} bones, XRHand={isXRHand}).", this);
        }
    }

    private void SetVisible(bool value)
    {
        liveVisible = value;
        _lookTimer = 0f;
        if (value) _snapNextFrame = true;
        panel.SetActive(value);

        if (debugLogs)
            Debug.Log($"[ArmPanel] {(value ? "VISIBLE" : "HIDDEN")} (angle {liveAngle:F0} deg, dist {liveDistance:F2}m)", this);
    }

    private void UpdateDebugText()
    {
        if (!showDebugText || vrDebugText == null) return;
        vrDebugText.text = $"Angle: {liveAngle:F0} deg | Dist: {liveDistance:F2}m\n{liveStatus}";
    }

    private Vector3 SafeDir(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        return d.sqrMagnitude > 0.00001f ? d.normalized : Vector3.zero;
    }

    private void OnGUI()
    {
        if (!showEditorOnGui) return;
        GUI.Box(new Rect(10, 10, 320, 80),
            $"ARM PANEL DEBUG\nAngle: {liveAngle:F0} deg (Show < {showAngle} | Hide > {hideAngle})\nDist: {liveDistance:F2}m | Side: {liveDetectedSide}\nVisible: {liveVisible} ({liveStatus})");
    }

    private void OnDrawGizmos()
    {
        if (!drawGizmos || !_bonesReady || _wrist == null) return;

        Vector3 handForward = SafeDir(_wrist.position, _middleBase.position);
        Vector3 across = SafeDir(_pinkyBase.position, _indexBase.position);
        Vector3 dorsalNormal = Vector3.Cross(handForward, across).normalized;
        if (!_isLeftHand) dorsalNormal = -dorsalNormal;
        Vector3 faceNormal = panelSide == PanelSide.BackOfHand ? dorsalNormal : -dorsalNormal;

        Gizmos.color = liveVisible ? Color.green : Color.red;
        Gizmos.DrawRay(_wrist.position, faceNormal * 0.2f);
        Gizmos.DrawWireSphere(_wrist.position, 0.02f);

        if (head != null)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(_wrist.position, head.position);
        }
    }
}