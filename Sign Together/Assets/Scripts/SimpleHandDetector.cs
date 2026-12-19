using System;
using System.Collections.Generic;
using UnityEngine;

public class SimpleHandDetector : MonoBehaviour
{
    public enum DirectionTarget
    {
        Any,
        Up,
        Down,
        Forward,
        Backward,
        Left,
        Right,
        Horizontal
    }

    [Serializable]
    public struct RangeSetting
    {
        public bool use;
        [Range(0f, 1f)] public float min;
        [Range(0f, 1f)] public float max;
    }

    [Serializable]
    public struct DistSetting
    {
        public bool use;
        [Range(0f, 2f)] public float min;
        [Range(0f, 2f)] public float max;
    }

    [Serializable]
    public struct SignedSetting
    {
        public bool use;
        [Range(-1f, 1.5f)] public float min;
        [Range(-1f, 1.5f)] public float max;
    }

    [Serializable]
    public class GestureRule
    {
        public string letterName = "A";

        [Header("Curvatura (0 = recto, 1 = cerrado)")]
        public RangeSetting thumbCurl;
        public RangeSetting indexCurl;
        public RangeSetting middleCurl;
        public RangeSetting ringCurl;
        public RangeSetting pinkyCurl;

        [Header("Distancias (0 = tocándose, ~1+ = lejos)")]
        public DistSetting thumbToIndexTip;
        public DistSetting thumbToMiddleTip;
        public DistSetting thumbToPinkyBase;
        public DistSetting indexToMiddleTip;
        public DistSetting middleToRingTip;

        [Header("Cruce de dedos (positivo = paralelos/V, <=0 = cruzados)")]
        public SignedSetting indexMiddleCross;

        [Header("Orientación respecto a tu cabeza")]
        public DirectionTarget handDirection = DirectionTarget.Any;
        public DirectionTarget indexDirection = DirectionTarget.Any;
        [Range(10f, 90f)] public float maxDirectionAngle = 50f;

        [Header("Posición respecto a la cara (opcional, ej. H)")]
        public bool requireNearFace;
        [Range(0.1f, 0.8f)] public float maxDistanceToFace = 0.30f;
    }

    private class FingerBones
    {
        public Transform baseJoint;
        public Transform midJoint;
        public Transform distJoint;
        public Transform tip;
        public bool IsReady => baseJoint != null && midJoint != null && tip != null;
    }

    [Header("Déjalo vacío: se busca solo en este objeto")]
    [SerializeField] private OVRHand targetHand;
    [SerializeField] private OVRSkeleton targetSkeleton;

    [Header("Reglas de cada letra (ajústalas con sliders)")]
    [SerializeField] private List<GestureRule> gestures = CreateDefaultGestures();

    [Header("Console")]
    [SerializeField] private float logInterval = 0.5f;

    [Header("Valores EN VIVO (solo lectura para calibrar en Play)")]
    [SerializeField] private string liveDetected = "...";
    [SerializeField, Range(0f, 1f)] private float liveThumbCurl;
    [SerializeField, Range(0f, 1f)] private float liveIndexCurl;
    [SerializeField, Range(0f, 1f)] private float liveMiddleCurl;
    [SerializeField, Range(0f, 1f)] private float liveRingCurl;
    [SerializeField, Range(0f, 1f)] private float livePinkyCurl;
    [SerializeField] private float liveThumbIndexTip;
    [SerializeField] private float liveThumbMiddleTip;
    [SerializeField] private float liveThumbPinkyBase;
    [SerializeField] private float liveIndexMiddleTip;
    [SerializeField] private float liveMiddleRingTip;
    [SerializeField] private float liveIndexMiddleCross;
    [SerializeField] private Vector3 liveHandDir;
    [SerializeField] private Vector3 liveIndexDir;
    [SerializeField] private float liveFaceDistance;

    [Header("Diagnóstico (elige una letra para ver qué regla falla)")]
    [SerializeField] private string debugTargetLetter = "R";
    [SerializeField] private string liveDebugReason = "";

    // Propiedad pública para que el texto flotante de VR lea la letra detectada
    public string CurrentLetter => liveDetected;
    public bool IsHandTracked => _bonesReady && targetHand != null && targetSkeleton != null && targetHand.IsTracked && targetSkeleton.IsDataValid;
    public float LiveThumbCurl => liveThumbCurl;
    public float LiveIndexCurl => liveIndexCurl;
    public float LiveMiddleCurl => liveMiddleCurl;
    public float LiveRingCurl => liveRingCurl;
    public float LivePinkyCurl => livePinkyCurl;
    public float LiveThumbIndexTip => liveThumbIndexTip;
    public float LiveThumbMiddleTip => liveThumbMiddleTip;
    public float LiveThumbPinkyBase => liveThumbPinkyBase;
    public float LiveIndexMiddleTip => liveIndexMiddleTip;
    public float LiveMiddleRingTip => liveMiddleRingTip;
    public float LiveIndexMiddleCross => liveIndexMiddleCross;
    public Vector3 LiveHandDir => liveHandDir;
    public Vector3 LiveIndexDir => liveIndexDir;
    public float LiveFaceDistance => liveFaceDistance;
    public Vector3 WristWorldPos => _wrist != null ? _wrist.position : Vector3.zero;
    public Vector3 PalmWorldPos => (_wrist != null && _middle.baseJoint != null) ? (_wrist.position + _middle.baseJoint.position) * 0.5f : Vector3.zero;
    public Vector3 ThumbTipWorldPos => _thumbTip != null ? _thumbTip.position : Vector3.zero;
    public Vector3 IndexTipWorldPos => _index.tip != null ? _index.tip.position : Vector3.zero;
    public Vector3 MiddleTipWorldPos => _middle.tip != null ? _middle.tip.position : Vector3.zero;
    public Vector3 PinkyTipWorldPos => _pinky.tip != null ? _pinky.tip.position : Vector3.zero;

    private Transform _wrist;
    private Transform _thumbMeta, _thumbBase, _thumbMid, _thumbTip;
    private readonly FingerBones _index = new FingerBones();
    private readonly FingerBones _middle = new FingerBones();
    private readonly FingerBones _ring = new FingerBones();
    private readonly FingerBones _pinky = new FingerBones();

    private bool _bonesReady;
    private bool _warnedMissing;
    private float _nextLogTime;
    private string _debugForcedLetter = "";

    public void SetDebugLetter(string letter)
    {
        _debugForcedLetter = letter ?? "";
    }

    public string CurrentDetectedLetter => liveDetected;

    private void Start()
    {
        if (targetHand == null) targetHand = GetComponent<OVRHand>();
        if (targetSkeleton == null) targetSkeleton = GetComponent<OVRSkeleton>();

        if (targetHand == null || targetSkeleton == null)
            Debug.LogError("[Hand] Pon este script en '[BuildingBlock] Hand Tracking right' (o left).");
    }

    private void Update()
    {
        if (!string.IsNullOrEmpty(_debugForcedLetter))
        {
            liveDetected = _debugForcedLetter;
            return;
        }

        if (targetHand == null || targetSkeleton == null) return;

        if (!targetHand.IsTracked || !targetSkeleton.IsDataValid)
        {
            liveDetected = "...";
            return;
        }

        if (!_bonesReady)
        {
            TryCacheBones();
            if (!_bonesReady) return;
        }

        UpdateLiveValues();
        liveDetected = EvaluateGestures();
        UpdateDebugReason();

        if (Time.time >= _nextLogTime)
        {
            _nextLogTime = Time.time + logInterval;
            Debug.Log($"[Hand] Letra: {liveDetected} | " +
                      $"Curl T:{liveThumbCurl:F2} I:{liveIndexCurl:F2} M:{liveMiddleCurl:F2} R:{liveRingCurl:F2} P:{livePinkyCurl:F2} | " +
                      $"T-I:{liveThumbIndexTip:F2} T-M:{liveThumbMiddleTip:F2} T-PB:{liveThumbPinkyBase:F2} " +
                      $"I-M:{liveIndexMiddleTip:F2} M-R:{liveMiddleRingTip:F2} Cross:{liveIndexMiddleCross:F2} | " +
                      $"Cara:{liveFaceDistance:F2}m");
        }
    }

    private void UpdateLiveValues()
    {
        // Curvatura por ángulos (independiente del tamaño de la mano)
        liveThumbCurl = ComputeThumbCurl();
        liveIndexCurl = ComputeFingerCurl(_index);
        liveMiddleCurl = ComputeFingerCurl(_middle);
        liveRingCurl = ComputeFingerCurl(_ring);
        livePinkyCurl = ComputeFingerCurl(_pinky);

        // Distancias normalizadas al tamaño de la palma
        float palmSize = Mathf.Max(Vector3.Distance(_wrist.position, _middle.baseJoint.position), 0.02f);
        liveThumbIndexTip = Vector3.Distance(_thumbTip.position, _index.tip.position) / palmSize;
        liveThumbMiddleTip = Vector3.Distance(_thumbTip.position, _middle.tip.position) / palmSize;
        liveThumbPinkyBase = Vector3.Distance(_thumbTip.position, _pinky.baseJoint.position) / palmSize;
        liveIndexMiddleTip = Vector3.Distance(_index.tip.position, _middle.tip.position) / palmSize;
        liveMiddleRingTip = Vector3.Distance(_middle.tip.position, _ring.tip.position) / palmSize;

        // Proyección con signo de las puntas índice-corazón sobre el eje de los nudillos
        // Funciona igual para mano izquierda y derecha
        Vector3 knuckleAxis = SafeDir(_index.baseJoint.position, _middle.baseJoint.position);
        liveIndexMiddleCross = Vector3.Dot(_middle.tip.position - _index.tip.position, knuckleAxis) / palmSize;

        // Orientación relativa a hacia dónde miras (solo giro horizontal Y)
        Transform cam = Camera.main != null ? Camera.main.transform : null;
        Quaternion invHeadYaw = cam != null
            ? Quaternion.Inverse(Quaternion.Euler(0f, cam.eulerAngles.y, 0f))
            : Quaternion.identity;

        liveHandDir = invHeadYaw * SafeDir(_wrist.position, _middle.baseJoint.position);
        liveIndexDir = invHeadYaw * SafeDir(_index.baseJoint.position, _index.tip.position);
        liveFaceDistance = cam != null
            ? Vector3.Distance(_middle.baseJoint.position, cam.position)
            : 999f;
    }

    private string EvaluateGestures()
    {
        string bestLetter = "...";
        int bestRuleCount = -1;
        float bestError = float.MaxValue;

        foreach (var g in gestures)
        {
            if (g == null) continue;

            int rules = 0;
            float err = 0f;

            if (!CheckRange(g.thumbCurl, liveThumbCurl, ref rules, ref err)) continue;
            if (!CheckRange(g.indexCurl, liveIndexCurl, ref rules, ref err)) continue;
            if (!CheckRange(g.middleCurl, liveMiddleCurl, ref rules, ref err)) continue;
            if (!CheckRange(g.ringCurl, liveRingCurl, ref rules, ref err)) continue;
            if (!CheckRange(g.pinkyCurl, livePinkyCurl, ref rules, ref err)) continue;

            if (!CheckDist(g.thumbToIndexTip, liveThumbIndexTip, ref rules, ref err)) continue;
            if (!CheckDist(g.thumbToMiddleTip, liveThumbMiddleTip, ref rules, ref err)) continue;
            if (!CheckDist(g.thumbToPinkyBase, liveThumbPinkyBase, ref rules, ref err)) continue;
            if (!CheckDist(g.indexToMiddleTip, liveIndexMiddleTip, ref rules, ref err)) continue;
            if (!CheckDist(g.middleToRingTip, liveMiddleRingTip, ref rules, ref err)) continue;

            if (!CheckSigned(g.indexMiddleCross, liveIndexMiddleCross, ref rules, ref err)) continue;

            if (!CheckDirection(g.handDirection, g.maxDirectionAngle, liveHandDir, ref rules, ref err)) continue;
            if (!CheckDirection(g.indexDirection, g.maxDirectionAngle, liveIndexDir, ref rules, ref err)) continue;

            if (g.requireNearFace)
            {
                if (liveFaceDistance > g.maxDistanceToFace) continue;
                rules += 2;
                err += liveFaceDistance / Mathf.Max(g.maxDistanceToFace, 0.05f);
            }

            if (rules == 0) continue;

            float avgError = err / rules;
            if (rules > bestRuleCount || (rules == bestRuleCount && avgError < bestError))
            {
                bestRuleCount = rules;
                bestError = avgError;
                bestLetter = g.letterName;
            }
        }

        return bestLetter;
    }

    private float ComputeFingerCurl(FingerBones f)
    {
        float mcp = Vector3.Angle(f.baseJoint.position - _wrist.position, f.midJoint.position - f.baseJoint.position);

        if (f.distJoint != null)
        {
            float pip = Vector3.Angle(f.midJoint.position - f.baseJoint.position, f.distJoint.position - f.midJoint.position);
            float dip = Vector3.Angle(f.distJoint.position - f.midJoint.position, f.tip.position - f.distJoint.position);
            return Mathf.Clamp01(Mathf.InverseLerp(25f, 220f, mcp + pip + dip));
        }

        float combined = Vector3.Angle(f.midJoint.position - f.baseJoint.position, f.tip.position - f.midJoint.position);
        return Mathf.Clamp01(Mathf.InverseLerp(20f, 180f, mcp + combined));
    }

    private float ComputeThumbCurl()
    {
        if (_thumbMeta != null && _thumbMid != null)
        {
            float t1 = Vector3.Angle(_thumbBase.position - _thumbMeta.position, _thumbMid.position - _thumbBase.position);
            float t2 = Vector3.Angle(_thumbMid.position - _thumbBase.position, _thumbTip.position - _thumbMid.position);
            return Mathf.Clamp01(Mathf.InverseLerp(15f, 110f, t1 + t2));
        }
        if (_thumbMid != null)
        {
            float t = Vector3.Angle(_thumbMid.position - _thumbBase.position, _thumbTip.position - _thumbMid.position);
            return Mathf.Clamp01(Mathf.InverseLerp(10f, 65f, t));
        }
        return 0f;
    }

    private bool CheckRange(RangeSetting s, float val, ref int ruleCount, ref float totalError)
    {
        if (!s.use) return true;
        float lo = Mathf.Min(s.min, s.max);
        float hi = Mathf.Max(s.min, s.max);
        if (val < lo || val > hi) return false;

        ruleCount++;
        float mid = (lo + hi) * 0.5f;
        float half = Mathf.Max((hi - lo) * 0.5f, 0.05f);
        totalError += Mathf.Abs(val - mid) / half;
        return true;
    }

    private bool CheckDist(DistSetting s, float val, ref int ruleCount, ref float totalError)
    {
        if (!s.use) return true;
        float lo = Mathf.Min(s.min, s.max);
        float hi = Mathf.Max(s.min, s.max);
        if (val < lo || val > hi) return false;

        ruleCount++;
        float mid = (lo + hi) * 0.5f;
        float half = Mathf.Max((hi - lo) * 0.5f, 0.05f);
        totalError += Mathf.Abs(val - mid) / half;
        return true;
    }

    private bool CheckSigned(SignedSetting s, float val, ref int ruleCount, ref float totalError)
    {
        if (!s.use) return true;
        float lo = Mathf.Min(s.min, s.max);
        float hi = Mathf.Max(s.min, s.max);
        if (val < lo || val > hi) return false;

        ruleCount++;
        float mid = (lo + hi) * 0.5f;
        float half = Mathf.Max((hi - lo) * 0.5f, 0.05f);
        totalError += Mathf.Abs(val - mid) / half;
        return true;
    }

    private bool CheckDirection(DirectionTarget target, float maxAngle, Vector3 dir, ref int ruleCount, ref float totalError)
    {
        if (target == DirectionTarget.Any) return true;
        if (dir.sqrMagnitude < 0.0001f) return false;

        float angle = GetDirectionAngle(target, dir);
        if (angle > maxAngle) return false;

        ruleCount++;
        totalError += angle / Mathf.Max(maxAngle, 1f);
        return true;
    }

    private float GetDirectionAngle(DirectionTarget target, Vector3 dir)
    {
        if (target == DirectionTarget.Horizontal)
            return Mathf.Asin(Mathf.Clamp01(Mathf.Abs(dir.y))) * Mathf.Rad2Deg;

        Vector3 refDir;
        switch (target)
        {
            case DirectionTarget.Up: refDir = Vector3.up; break;
            case DirectionTarget.Down: refDir = Vector3.down; break;
            case DirectionTarget.Forward: refDir = Vector3.forward; break;
            case DirectionTarget.Backward: refDir = Vector3.back; break;
            case DirectionTarget.Left: refDir = Vector3.left; break;
            case DirectionTarget.Right: refDir = Vector3.right; break;
            default: refDir = Vector3.up; break;
        }
        return Vector3.Angle(dir, refDir);
    }

    private Vector3 SafeDir(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        return d.sqrMagnitude > 0.00001f ? d.normalized : Vector3.zero;
    }

    private void UpdateDebugReason()
    {
        if (string.IsNullOrWhiteSpace(debugTargetLetter))
        {
            liveDebugReason = "";
            return;
        }

        string target = debugTargetLetter.Trim();
        GestureRule g = gestures.Find(x =>
            x != null && string.Equals(x.letterName, target, StringComparison.OrdinalIgnoreCase));

        if (g == null)
        {
            liveDebugReason = $"No existe '{target}' en Gestures";
            return;
        }

        List<string> fails = new List<string>();
        CheckRangeDebug(g.thumbCurl, liveThumbCurl, "thumbCurl", fails);
        CheckRangeDebug(g.indexCurl, liveIndexCurl, "indexCurl", fails);
        CheckRangeDebug(g.middleCurl, liveMiddleCurl, "middleCurl", fails);
        CheckRangeDebug(g.ringCurl, liveRingCurl, "ringCurl", fails);
        CheckRangeDebug(g.pinkyCurl, livePinkyCurl, "pinkyCurl", fails);

        CheckDistDebug(g.thumbToIndexTip, liveThumbIndexTip, "thumbToIndexTip", fails);
        CheckDistDebug(g.thumbToMiddleTip, liveThumbMiddleTip, "thumbToMiddleTip", fails);
        CheckDistDebug(g.thumbToPinkyBase, liveThumbPinkyBase, "thumbToPinkyBase", fails);
        CheckDistDebug(g.indexToMiddleTip, liveIndexMiddleTip, "indexToMiddleTip", fails);
        CheckDistDebug(g.middleToRingTip, liveMiddleRingTip, "middleToRingTip", fails);

        CheckSignedDebug(g.indexMiddleCross, liveIndexMiddleCross, "indexMiddleCross", fails);

        CheckDirDebug(g.handDirection, g.maxDirectionAngle, liveHandDir, "handDir", fails);
        CheckDirDebug(g.indexDirection, g.maxDirectionAngle, liveIndexDir, "indexDir", fails);

        if (g.requireNearFace && liveFaceDistance > g.maxDistanceToFace)
            fails.Add($"cara {liveFaceDistance:F2}m > {g.maxDistanceToFace:F2}m");

        liveDebugReason = fails.Count == 0
            ? "OK (cumple todas las reglas)"
            : string.Join(" | ", fails);
    }

    private void CheckRangeDebug(RangeSetting s, float val, string label, List<string> fails)
    {
        if (!s.use) return;
        float lo = Mathf.Min(s.min, s.max);
        float hi = Mathf.Max(s.min, s.max);
        if (val < lo || val > hi)
            fails.Add($"{label} {val:F2} fuera de [{lo:F2}-{hi:F2}]");
    }

    private void CheckDistDebug(DistSetting s, float val, string label, List<string> fails)
    {
        if (!s.use) return;
        float lo = Mathf.Min(s.min, s.max);
        float hi = Mathf.Max(s.min, s.max);
        if (val < lo || val > hi)
            fails.Add($"{label} {val:F2} fuera de [{lo:F2}-{hi:F2}]");
    }

    private void CheckSignedDebug(SignedSetting s, float val, string label, List<string> fails)
    {
        if (!s.use) return;
        float lo = Mathf.Min(s.min, s.max);
        float hi = Mathf.Max(s.min, s.max);
        if (val < lo || val > hi)
            fails.Add($"{label} {val:F2} fuera de [{lo:F2}-{hi:F2}]");
    }

    private void CheckDirDebug(DirectionTarget target, float maxAngle, Vector3 dir, string label, List<string> fails)
    {
        if (target == DirectionTarget.Any) return;
        if (dir.sqrMagnitude < 0.0001f)
        {
            fails.Add($"{label} sin vector válido");
            return;
        }

        float angle = GetDirectionAngle(target, dir);
        if (angle > maxAngle)
            fails.Add($"{label} {angle:F0}° > {maxAngle:F0}° ({target})");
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
            if (!_warnedMissing)
            {
                _warnedMissing = true;
                Debug.LogError($"[Hand] Este OVRSkeleton es de cuerpo ({skelName}, {boneCount} huesos), no de mano.");
            }
            return;
        }

        // Usamos el ID numérico porque Hand_*, Body_* y XRHand_* comparten los mismos valores
        // y bone.Id.ToString() devuelve nombres "Body_*" incluso en un esqueleto de mano.
        bool isXRHand = boneCount >= 26 || skelName.StartsWith("XRHand");

        foreach (var bone in targetSkeleton.Bones)
        {
            if (bone == null || bone.Transform == null) continue;
            int id = (int)bone.Id;

            if (isXRHand)
            {
                // Esqueleto OpenXR (26 huesos: 0..25)
                switch (id)
                {
                    case 1: _wrist = bone.Transform; break;     // XRHand_Wrist
                    case 2: _thumbMeta = bone.Transform; break; // XRHand_ThumbMetacarpal
                    case 3: _thumbBase = bone.Transform; break; // XRHand_ThumbProximal
                    case 4: _thumbMid = bone.Transform; break; // XRHand_ThumbDistal
                    case 5: _thumbTip = bone.Transform; break; // XRHand_ThumbTip

                    case 7: _index.baseJoint = bone.Transform; break;
                    case 8: _index.midJoint = bone.Transform; break;
                    case 9: _index.distJoint = bone.Transform; break;
                    case 10: _index.tip = bone.Transform; break;

                    case 12: _middle.baseJoint = bone.Transform; break;
                    case 13: _middle.midJoint = bone.Transform; break;
                    case 14: _middle.distJoint = bone.Transform; break;
                    case 15: _middle.tip = bone.Transform; break;

                    case 17: _ring.baseJoint = bone.Transform; break;
                    case 18: _ring.midJoint = bone.Transform; break;
                    case 19: _ring.distJoint = bone.Transform; break;
                    case 20: _ring.tip = bone.Transform; break;

                    case 22: _pinky.baseJoint = bone.Transform; break;
                    case 23: _pinky.midJoint = bone.Transform; break;
                    case 24: _pinky.distJoint = bone.Transform; break;
                    case 25: _pinky.tip = bone.Transform; break;
                }
            }
            else
            {
                // Esqueleto clásico OVR Hand (24 huesos: 0..23)
                switch (id)
                {
                    case 0: _wrist = bone.Transform; break;     // Hand_WristRoot
                    case 3: _thumbMeta = bone.Transform; break; // Hand_Thumb1
                    case 4: _thumbBase = bone.Transform; break; // Hand_Thumb2
                    case 5: _thumbMid = bone.Transform; break; // Hand_Thumb3
                    case 19: _thumbTip = bone.Transform; break; // Hand_ThumbTip

                    case 6: _index.baseJoint = bone.Transform; break;
                    case 7: _index.midJoint = bone.Transform; break;
                    case 8: _index.distJoint = bone.Transform; break;
                    case 20: _index.tip = bone.Transform; break;

                    case 9: _middle.baseJoint = bone.Transform; break;
                    case 10: _middle.midJoint = bone.Transform; break;
                    case 11: _middle.distJoint = bone.Transform; break;
                    case 21: _middle.tip = bone.Transform; break;

                    case 12: _ring.baseJoint = bone.Transform; break;
                    case 13: _ring.midJoint = bone.Transform; break;
                    case 14: _ring.distJoint = bone.Transform; break;
                    case 22: _ring.tip = bone.Transform; break;

                    case 16: _pinky.baseJoint = bone.Transform; break;
                    case 17: _pinky.midJoint = bone.Transform; break;
                    case 18: _pinky.distJoint = bone.Transform; break;
                    case 23: _pinky.tip = bone.Transform; break;
                }
            }
        }

        _bonesReady = _wrist != null && _thumbBase != null && _thumbTip != null &&
                      _index.IsReady && _middle.IsReady && _ring.IsReady && _pinky.IsReady;

        if (_bonesReady)
        {
            Debug.Log($"[Hand] Huesos mapeados correctamente ({skelName}, {boneCount} huesos, XRHand={isXRHand}).");
        }
        else if (!_warnedMissing)
        {
            _warnedMissing = true;
            string sample = "";
            for (int i = 0; i < Mathf.Min(8, targetSkeleton.Bones.Count); i++)
            {
                var b = targetSkeleton.Bones[i];
                if (b != null) sample += (int)b.Id + " ";
            }
            Debug.LogWarning($"[Hand] Faltan huesos ({skelName}, {boneCount} huesos, XRHand={isXRHand}). Primeros IDs numéricos: {sample}");
        }
    }

    private static RangeSetting Curl(float min, float max) => new RangeSetting { use = true, min = min, max = max };
    private static DistSetting Dist(float min, float max) => new DistSetting { use = true, min = min, max = max };

    private static List<GestureRule> CreateDefaultGestures()
    {
        return new List<GestureRule>
        {
            new GestureRule
            {
                letterName = "A",
                indexCurl = Curl(0.65f, 1f),
                middleCurl = Curl(0.65f, 1f),
                ringCurl = Curl(0.65f, 1f),
                pinkyCurl = Curl(0.65f, 1f),
                thumbToPinkyBase = Dist(0.65f, 1.30f),
                handDirection = DirectionTarget.Horizontal,
                maxDirectionAngle = 55f
            },
            new GestureRule
            {
                letterName = "B",
                indexCurl = Curl(0f, 0.30f),
                middleCurl = Curl(0f, 0.30f),
                ringCurl = Curl(0f, 0.30f),
                pinkyCurl = Curl(0f, 0.30f),
                indexToMiddleTip = Dist(0f, 0.42f),
                middleToRingTip = Dist(0f, 0.42f),
                handDirection = DirectionTarget.Horizontal,
                maxDirectionAngle = 50f
            },
            new GestureRule
            {
                letterName = "C",
                indexCurl = Curl(0.25f, 0.68f),
                middleCurl = Curl(0.25f, 0.68f),
                ringCurl = Curl(0.25f, 0.68f),
                pinkyCurl = Curl(0.25f, 0.68f),
                thumbToIndexTip = Dist(0.45f, 1.25f)
            },
            new GestureRule
            {
                letterName = "D",
                indexCurl = Curl(0f, 0.30f),
                middleCurl = Curl(0.35f, 1f),
                ringCurl = Curl(0.35f, 1f),
                pinkyCurl = Curl(0.35f, 1f),
                thumbToMiddleTip = Dist(0f, 0.45f),
                indexDirection = DirectionTarget.Up,
                maxDirectionAngle = 65f
            },
            new GestureRule
            {
                letterName = "E",
                indexCurl = Curl(0.50f, 0.95f),
                middleCurl = Curl(0.50f, 0.95f),
                ringCurl = Curl(0.50f, 0.95f),
                pinkyCurl = Curl(0.50f, 0.95f),
                thumbToPinkyBase = Dist(1.05f, 2f),
                handDirection = DirectionTarget.Up,
                maxDirectionAngle = 55f
            },
            new GestureRule
            {
                letterName = "F",
                indexCurl = Curl(0f, 0.35f),
                middleCurl = Curl(0f, 0.38f),
                ringCurl = Curl(0.60f, 1f),
                pinkyCurl = Curl(0.60f, 1f),
                indexToMiddleTip = Dist(0.25f, 1.20f),
                thumbToPinkyBase = Dist(0.55f, 1.35f),
                indexDirection = DirectionTarget.Horizontal,
                maxDirectionAngle = 55f
            },
            new GestureRule
            {
                letterName = "I",
                indexCurl = Curl(0.65f, 1f),
                middleCurl = Curl(0.65f, 1f),
                ringCurl = Curl(0.65f, 1f),
                pinkyCurl = Curl(0f, 0.30f),
                handDirection = DirectionTarget.Up,
                maxDirectionAngle = 55f
            },
            new GestureRule
            {
                letterName = "K",
                indexCurl = Curl(0f, 0.32f),
                middleCurl = Curl(0f, 0.38f),
                ringCurl = Curl(0.65f, 1f),
                pinkyCurl = Curl(0.65f, 1f),
                indexToMiddleTip = Dist(0.45f, 2f),
                thumbToPinkyBase = Dist(0f, 1.15f),
                indexDirection = DirectionTarget.Up,
                maxDirectionAngle = 55f
            },
            new GestureRule
            {
                letterName = "L",
                indexCurl = Curl(0f, 0.30f),
                middleCurl = Curl(0.65f, 1f),
                ringCurl = Curl(0.65f, 1f),
                pinkyCurl = Curl(0.65f, 1f),
                thumbToPinkyBase = Dist(1.05f, 2f),
                thumbToIndexTip = Dist(0.95f, 2f),
                indexDirection = DirectionTarget.Up,
                maxDirectionAngle = 50f
            },
            new GestureRule
            {
                letterName = "M",
                indexCurl = Curl(0f, 0.35f),
                middleCurl = Curl(0f, 0.35f),
                ringCurl = Curl(0f, 0.35f),
                pinkyCurl = Curl(0f, 0.35f),
                indexToMiddleTip = Dist(0f, 0.42f),
                middleToRingTip = Dist(0f, 0.42f),
                handDirection = DirectionTarget.Down,
                maxDirectionAngle = 55f
            },
            new GestureRule
            {
                letterName = "N",
                indexCurl = Curl(0f, 0.35f),
                middleCurl = Curl(0f, 0.35f),
                ringCurl = Curl(0.60f, 1f),
                pinkyCurl = Curl(0.60f, 1f),
                indexToMiddleTip = Dist(0.35f, 2f),
                handDirection = DirectionTarget.Down,
                maxDirectionAngle = 55f
            },
            new GestureRule
            {
                letterName = "O",
                indexCurl = Curl(0f, 0.30f),
                middleCurl = Curl(0.35f, 1f),
                ringCurl = Curl(0.35f, 1f),
                pinkyCurl = Curl(0.35f, 1f),
                thumbToMiddleTip = Dist(0f, 0.45f),
                indexDirection = DirectionTarget.Up,
                maxDirectionAngle = 30f
            },
            new GestureRule
            {
                letterName = "P",
                indexCurl = Curl(0f, 0.30f),
                middleCurl = Curl(0f, 0.30f),
                ringCurl = Curl(0f, 0.30f),
                pinkyCurl = Curl(0f, 0.30f),
                indexToMiddleTip = Dist(0f, 0.42f),
                middleToRingTip = Dist(0f, 0.42f),
                handDirection = DirectionTarget.Up,
                maxDirectionAngle = 50f
            },
            new GestureRule
            {
                letterName = "R",
                indexCurl = Curl(0f, 0.28f),
                middleCurl = Curl(0f, 0.28f),
                ringCurl = Curl(0.65f, 1f),
                pinkyCurl = Curl(0.65f, 1f),
                indexToMiddleTip = Dist(0f, 0.18f),
                handDirection = DirectionTarget.Horizontal,
                indexDirection = DirectionTarget.Horizontal,
                maxDirectionAngle = 28f
            },
            new GestureRule
            {
                letterName = "S",
                indexCurl = Curl(0f, 0.32f),
                middleCurl = Curl(0f, 0.32f),
                ringCurl = Curl(0.40f, 1f),
                pinkyCurl = Curl(0.40f, 1f),
                indexToMiddleTip = Dist(0.35f, 2f),
                thumbToPinkyBase = Dist(0f, 1.15f),
                indexDirection = DirectionTarget.Up,
                maxDirectionAngle = 45f
            },
            new GestureRule
            {
                letterName = "T",
                indexCurl = Curl(0f, 0.32f),
                middleCurl = Curl(0f, 0.32f),
                ringCurl = Curl(0.45f, 1f),
                pinkyCurl = Curl(0.45f, 1f),
                indexToMiddleTip = Dist(0.25f, 0.85f),
                indexDirection = DirectionTarget.Horizontal,
                maxDirectionAngle = 45f
            },
            new GestureRule
            {
                letterName = "U",
                indexCurl = Curl(0f, 0.30f),
                middleCurl = Curl(0f, 0.30f),
                ringCurl = Curl(0.65f, 1f),
                pinkyCurl = Curl(0.65f, 1f),
                indexToMiddleTip = Dist(0.35f, 2f),
                thumbToPinkyBase = Dist(0f, 1.05f),
                handDirection = DirectionTarget.Up,
                maxDirectionAngle = 50f
            }
        };
    }
}