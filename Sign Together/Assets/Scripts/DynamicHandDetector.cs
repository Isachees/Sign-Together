using System;
using System.Collections.Generic;
using UnityEngine;

public class DynamicHandDetector : MonoBehaviour
{
    public enum TrackPoint
    {
        Wrist,
        PalmCenter,
        ThumbTip,
        IndexTip,
        MiddleTip,
        PinkyTip
    }

    public enum MotionType
    {
        None,
        LateralWave,
        HorizontalLine,
        DownArc,
        Circle,
        SmallArc,
        ZigZagZ
    }

    [Serializable]
    public class DynamicGestureRule
    {
        public string letterName = "J";
        public int priority = 5;

        [Header("Base pose: reuse a static letter...")]
        public bool useStaticLetterMatch;
        public string requiredStaticLetter = "";

        [Header("...or define base pose with sliders (if unchecked above)")]
        public SimpleHandDetector.RangeSetting thumbCurl;
        public SimpleHandDetector.RangeSetting indexCurl;
        public SimpleHandDetector.RangeSetting middleCurl;
        public SimpleHandDetector.RangeSetting ringCurl;
        public SimpleHandDetector.RangeSetting pinkyCurl;
        public SimpleHandDetector.DistSetting thumbToIndexTip;
        public SimpleHandDetector.DistSetting thumbToMiddleTip;
        public SimpleHandDetector.DistSetting thumbToPinkyBase;
        public SimpleHandDetector.DistSetting indexToMiddleTip;
        public SimpleHandDetector.DistSetting middleToRingTip;
        public SimpleHandDetector.DirectionTarget handDirection = SimpleHandDetector.DirectionTarget.Any;
        public SimpleHandDetector.DirectionTarget indexDirection = SimpleHandDetector.DirectionTarget.Any;
        [Range(10f, 90f)] public float maxDirectionAngle = 55f;
        public bool requireNearFace;
        [Range(0.1f, 0.8f)] public float maxDistanceToFace = 0.35f;

        [Header("Motion rules")]
        public TrackPoint trackPoint = TrackPoint.IndexTip;
        public MotionType motion = MotionType.SmallArc;
        [Range(0.3f, 2.0f)] public float windowDuration = 1.0f;
        [Range(0.05f, 0.6f)] public float minPoseHoldBeforeTrigger = 0.15f;
        [Tooltip("Meters: minimum displacement (HorizontalLine/DownArc), segment amplitude (LateralWave/ZigZagZ), or radius reference (Circle).")]
        [Range(0.015f, 0.25f)] public float minDistance = 0.04f;
        [Tooltip("For Circle (e.g. 200 deg) and SmallArc (e.g. 40 deg).")]
        [Range(15f, 360f)] public float minAngleDegrees = 45f;
        [Tooltip("For LateralWave: minimum number of direction reversals.")]
        [Range(1, 5)] public int minReversals = 2;
        [Tooltip("For HorizontalLine: 1 = completely straight.")]
        [Range(0.3f, 1.0f)] public float minStraightness = 0.65f;
        [Tooltip("Optional (e.g. X): requires how much the index finger must curl during the stroke.")]
        [Range(0f, 0.5f)] public float minIndexCurlIncrease = 0f;
    }

    private struct MotionSample
    {
        public float time;
        public Vector3 wrist;
        public Vector3 palm;
        public Vector3 thumbTip;
        public Vector3 indexTip;
        public Vector3 middleTip;
        public Vector3 pinkyTip;
        public float indexCurl;
    }

    [Header("Reference (leave empty if on the same object)")]
    [SerializeField] private SimpleHandDetector staticDetector;

    [Header("Global timing")]
    [SerializeField] private float poseGraceTime = 0.20f;
    [SerializeField] private float outputHoldDuration = 0.90f;
    [SerializeField] private float triggerCooldown = 0.60f;
    [SerializeField] private float logInterval = 0.25f;

    [Header("Dynamic rules (9 letters)")]
    [SerializeField] private List<DynamicGestureRule> rules = CreateDefaultRules();

    [Header("LIVE Values (read-only)")]
    [SerializeField] private string liveDynamicLetter = "";
    [SerializeField] private string debugTargetLetter = "Z";
    [SerializeField] private string liveDebugStatus = "";

    public bool HasDynamicLetter => !string.IsNullOrEmpty(liveDynamicLetter);
    public string ActiveDynamicLetter => liveDynamicLetter;
    public int TriggerCounter { get; private set; }
    public string CurrentLetter => HasDynamicLetter
        ? liveDynamicLetter
        : (staticDetector != null ? staticDetector.CurrentLetter : "...");

    private readonly List<MotionSample> _samples = new List<MotionSample>(180);
    private readonly List<Vector3> _ptsBuffer = new List<Vector3>(180);

    private float[] _poseHoldTime = Array.Empty<float>();
    private float[] _poseGraceLeft = Array.Empty<float>();
    private float[] _poseStartTime = Array.Empty<float>();

    private float _latchTimer;
    private float _cooldownTimer;
    private float _nextLogTime;

    private void Start()
    {
        if (staticDetector == null)
            staticDetector = GetComponent<SimpleHandDetector>();

        if (staticDetector == null)
            Debug.LogError("[DynamicHand] Attach this script to the same object as SimpleHandDetector or assign it to 'Static Detector'.");

        EnsureRuleArrays();
    }

    private void Update()
    {
        if (staticDetector == null) return;
        EnsureRuleArrays();

        if (_latchTimer > 0f)
        {
            _latchTimer -= Time.deltaTime;
            if (_latchTimer <= 0f) liveDynamicLetter = "";
        }

        if (_cooldownTimer > 0f)
            _cooldownTimer -= Time.deltaTime;

        if (!staticDetector.IsHandTracked)
        {
            _samples.Clear();
            ResetPoseTimers();
            liveDebugStatus = "Hand not tracked";
            return;
        }

        RecordSample();
        PruneOldSamples();

        int bestIndex = -1;
        int bestPriority = int.MinValue;

        for (int i = 0; i < rules.Count; i++)
        {
            DynamicGestureRule r = rules[i];
            if (r == null || r.motion == MotionType.None) continue;

            bool poseOk = EvaluateBasePose(r);
            if (poseOk)
            {
                if (_poseHoldTime[i] <= 0f && _poseGraceLeft[i] <= 0f)
                    _poseStartTime[i] = Time.time;

                _poseHoldTime[i] += Time.deltaTime;
                _poseGraceLeft[i] = poseGraceTime;
            }
            else if (_poseGraceLeft[i] > 0f)
            {
                _poseGraceLeft[i] -= Time.deltaTime;
            }
            else
            {
                _poseHoldTime[i] = 0f;
                _poseStartTime[i] = Time.time;
            }

            bool isDebugTarget = !string.IsNullOrWhiteSpace(debugTargetLetter) &&
                                 string.Equals(r.letterName, debugTargetLetter.Trim(), StringComparison.OrdinalIgnoreCase);

            bool activeWindow = _poseHoldTime[i] >= r.minPoseHoldBeforeTrigger;
            if (!activeWindow && !isDebugTarget) continue;

            bool motionOk = EvaluateMotion(r, _poseStartTime[i], out string metrics, out string failReason);

            if (isDebugTarget)
            {
                if (_poseHoldTime[i] <= 0f)
                    liveDebugStatus = r.useStaticLetterMatch
                        ? $"Base pose NOT active (waiting for static '{r.requiredStaticLetter}', current '{staticDetector.CurrentLetter}')"
                        : "Base pose NOT active (check curl/dist/dir)";
                else if (!activeWindow)
                    liveDebugStatus = $"Holding pose ({_poseHoldTime[i]:F2}/{r.minPoseHoldBeforeTrigger:F2}s) | {metrics}";
                else if (motionOk)
                    liveDebugStatus = $"DETECTED '{r.letterName}' | {metrics}";
                else
                    liveDebugStatus = $"Pose OK | {metrics} | Missing: {failReason}";
            }

            if (_cooldownTimer <= 0f && activeWindow && motionOk && r.priority > bestPriority)
            {
                bestPriority = r.priority;
                bestIndex = i;
            }
        }

        if (bestIndex >= 0)
        {
            string matched = rules[bestIndex].letterName;
            liveDynamicLetter = matched;
            _latchTimer = outputHoldDuration;
            _cooldownTimer = triggerCooldown;
            TriggerCounter++;

            // Reset the window start time of all rules to avoid chaining false triggers
            for (int i = 0; i < rules.Count; i++)
                _poseStartTime[i] = Time.time;

            if (Time.time >= _nextLogTime)
            {
                _nextLogTime = Time.time + logInterval;
                Debug.Log($"[DynamicHand] Dynamic gesture detected: {matched}");
            }
        }
    }

    private void RecordSample()
    {
        _samples.Add(new MotionSample
        {
            time = Time.time,
            wrist = staticDetector.WristWorldPos,
            palm = staticDetector.PalmWorldPos,
            thumbTip = staticDetector.ThumbTipWorldPos,
            indexTip = staticDetector.IndexTipWorldPos,
            middleTip = staticDetector.MiddleTipWorldPos,
            pinkyTip = staticDetector.PinkyTipWorldPos,
            indexCurl = staticDetector.LiveIndexCurl
        });
    }

    private void PruneOldSamples()
    {
        float maxWindow = 1.6f;
        for (int i = 0; i < rules.Count; i++)
        {
            if (rules[i] != null && rules[i].windowDuration > maxWindow)
                maxWindow = rules[i].windowDuration;
        }

        float cutoff = Time.time - (maxWindow + 0.25f);
        int removeCount = 0;
        while (removeCount < _samples.Count && _samples[removeCount].time < cutoff)
            removeCount++;

        if (removeCount > 0)
            _samples.RemoveRange(0, removeCount);
    }

    private bool EvaluateBasePose(DynamicGestureRule r)
    {
        if (r.useStaticLetterMatch)
        {
            if (string.IsNullOrWhiteSpace(r.requiredStaticLetter)) return false;
            return string.Equals(staticDetector.CurrentLetter, r.requiredStaticLetter.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        int checkedRules = 0;
        if (!CheckRange(r.thumbCurl, staticDetector.LiveThumbCurl, ref checkedRules)) return false;
        if (!CheckRange(r.indexCurl, staticDetector.LiveIndexCurl, ref checkedRules)) return false;
        if (!CheckRange(r.middleCurl, staticDetector.LiveMiddleCurl, ref checkedRules)) return false;
        if (!CheckRange(r.ringCurl, staticDetector.LiveRingCurl, ref checkedRules)) return false;
        if (!CheckRange(r.pinkyCurl, staticDetector.LivePinkyCurl, ref checkedRules)) return false;

        if (!CheckDist(r.thumbToIndexTip, staticDetector.LiveThumbIndexTip, ref checkedRules)) return false;
        if (!CheckDist(r.thumbToMiddleTip, staticDetector.LiveThumbMiddleTip, ref checkedRules)) return false;
        if (!CheckDist(r.thumbToPinkyBase, staticDetector.LiveThumbPinkyBase, ref checkedRules)) return false;
        if (!CheckDist(r.indexToMiddleTip, staticDetector.LiveIndexMiddleTip, ref checkedRules)) return false;
        if (!CheckDist(r.middleToRingTip, staticDetector.LiveMiddleRingTip, ref checkedRules)) return false;

        if (!CheckDir(r.handDirection, r.maxDirectionAngle, staticDetector.LiveHandDir, ref checkedRules)) return false;
        if (!CheckDir(r.indexDirection, r.maxDirectionAngle, staticDetector.LiveIndexDir, ref checkedRules)) return false;

        if (r.requireNearFace)
        {
            checkedRules++;
            if (staticDetector.LiveFaceDistance > r.maxDistanceToFace) return false;
        }

        return checkedRules > 0;
    }

    private bool EvaluateMotion(DynamicGestureRule r, float poseStartTime, out string metrics, out string failReason)
    {
        metrics = "";
        failReason = "";

        float cutoff = Mathf.Max(Time.time - r.windowDuration, poseStartTime);
        int firstIdx = -1;
        for (int i = 0; i < _samples.Count; i++)
        {
            if (_samples[i].time >= cutoff)
            {
                firstIdx = i;
                break;
            }
        }

        if (firstIdx < 0 || _samples.Count - firstIdx < 5)
        {
            failReason = "not enough samples yet";
            return false;
        }

        Transform cam = Camera.main != null ? Camera.main.transform : null;
        Quaternion invHeadYaw = cam != null
            ? Quaternion.Inverse(Quaternion.Euler(0f, cam.eulerAngles.y, 0f))
            : Quaternion.identity;

        Vector3 origin = GetPoint(_samples[firstIdx], r.trackPoint);
        _ptsBuffer.Clear();
        for (int i = firstIdx; i < _samples.Count; i++)
            _ptsBuffer.Add(invHeadYaw * (GetPoint(_samples[i], r.trackPoint) - origin));

        int n = _ptsBuffer.Count;
        float totalPath = 0f;
        for (int k = 1; k < n; k++)
            totalPath += Vector3.Distance(_ptsBuffer[k], _ptsBuffer[k - 1]);

        Vector3 netDelta = _ptsBuffer[n - 1] - _ptsBuffer[0];
        float netDist = netDelta.magnitude;
        float curlDelta = _samples[_samples.Count - 1].indexCurl - _samples[firstIdx].indexCurl;

        if (r.minIndexCurlIncrease > 0f && curlDelta < r.minIndexCurlIncrease)
        {
            metrics = $"Path:{totalPath:F2}m CurlDelta:{curlDelta:+0.00;-0.00}";
            failReason = $"index curl {curlDelta:F2} < {r.minIndexCurlIncrease:F2}";
            return false;
        }

        switch (r.motion)
        {
            case MotionType.HorizontalLine:
                {
                    float horizNet = new Vector2(netDelta.x, netDelta.z).magnitude;
                    float straightness = totalPath > 0.001f ? netDist / totalPath : 0f;
                    metrics = $"Horiz:{horizNet:F2}m Straight:{straightness:F2} dy:{netDelta.y:F2}m";

                    if (horizNet < r.minDistance) { failReason = $"horiz < {r.minDistance:F2}m"; return false; }
                    if (Mathf.Abs(netDelta.y) > horizNet * 0.55f) { failReason = "too much vertical movement"; return false; }
                    if (straightness < r.minStraightness) { failReason = $"straight < {r.minStraightness:F2}"; return false; }
                    return true;
                }

            case MotionType.DownArc:
                {
                    metrics = $"dy:{netDelta.y:F2}m dx:{netDelta.x:F2}m CurlDelta:{curlDelta:+0.00;-0.00}";
                    if (netDelta.y > -r.minDistance) { failReason = $"drop < {r.minDistance:F2}m"; return false; }
                    if (Mathf.Abs(netDelta.x) > Mathf.Abs(netDelta.y) * 1.25f) { failReason = "too much lateral movement"; return false; }
                    return true;
                }

            case MotionType.LateralWave:
                {
                    float minX = _ptsBuffer[0].x, maxX = _ptsBuffer[0].x;
                    float minY = _ptsBuffer[0].y, maxY = _ptsBuffer[0].y;
                    int dir = 0;
                    int reversals = 0;
                    float anchor = _ptsBuffer[0].x;
                    float stepMin = r.minDistance;

                    for (int k = 1; k < n; k++)
                    {
                        float x = _ptsBuffer[k].x;
                        float y = _ptsBuffer[k].y;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;

                        float dx = x - anchor;
                        if (dir == 0)
                        {
                            if (Mathf.Abs(dx) >= stepMin) { dir = dx > 0f ? 1 : -1; anchor = x; }
                        }
                        else if (dir == 1)
                        {
                            if (dx > 0f) anchor = x;
                            else if (dx <= -stepMin) { dir = -1; reversals++; anchor = x; }
                        }
                        else
                        {
                            if (dx < 0f) anchor = x;
                            else if (dx >= stepMin) { dir = 1; reversals++; anchor = x; }
                        }
                    }

                    float width = maxX - minX;
                    float height = maxY - minY;
                    metrics = $"Reversals:{reversals} Width:{width:F2}m Height:{height:F2}m";

                    if (reversals < r.minReversals) { failReason = $"reversals < {r.minReversals}"; return false; }
                    if (width < stepMin * 1.2f) { failReason = $"width < {stepMin * 1.2f:F2}m"; return false; }
                    if (height > Mathf.Max(width * 1.25f, 0.08f)) { failReason = "too much vertical movement"; return false; }
                    return true;
                }

            case MotionType.Circle:
                {
                    Vector3 center = Vector3.zero;
                    for (int k = 0; k < n; k++) center += _ptsBuffer[k];
                    center /= n;

                    float maxRad = 0f;
                    for (int k = 0; k < n; k++)
                    {
                        float dist = (_ptsBuffer[k] - center).magnitude;
                        if (dist > maxRad) maxRad = dist;
                    }

                    float sumXY = 0f, sumXZ = 0f;
                    Vector2 prevXY = Vector2.zero, prevXZ = Vector2.zero;
                    bool hasXY = false, hasXZ = false;
                    float minR = Mathf.Max(r.minDistance * 0.18f, 0.008f);

                    for (int k = 0; k < n; k++)
                    {
                        Vector3 d = _ptsBuffer[k] - center;
                        Vector2 dXY = new Vector2(d.x, d.y);
                        if (dXY.magnitude >= minR)
                        {
                            if (hasXY) sumXY += Vector2.SignedAngle(prevXY, dXY);
                            prevXY = dXY;
                            hasXY = true;
                        }
                        Vector2 dXZ = new Vector2(d.x, d.z);
                        if (dXZ.magnitude >= minR)
                        {
                            if (hasXZ) sumXZ += Vector2.SignedAngle(prevXZ, dXZ);
                            prevXZ = dXZ;
                            hasXZ = true;
                        }
                    }

                    float bestAngle = Mathf.Max(Mathf.Abs(sumXY), Mathf.Abs(sumXZ));
                    metrics = $"Turn:{bestAngle:F0} deg Radius:{maxRad:F2}m Path:{totalPath:F2}m";

                    if (maxRad < r.minDistance * 0.45f) { failReason = $"radius < {r.minDistance * 0.45f:F2}m"; return false; }
                    if (totalPath < r.minDistance * 2.0f) { failReason = $"path < {r.minDistance * 2.0f:F2}m"; return false; }
                    if (bestAngle < r.minAngleDegrees) { failReason = $"turn < {r.minAngleDegrees:F0} deg"; return false; }
                    return true;
                }

            case MotionType.SmallArc:
                {
                    float turnSum = 0f;
                    Vector3 prevDir = Vector3.zero;
                    Vector3 anchor = _ptsBuffer[0];
                    const float segMin = 0.008f;

                    for (int k = 1; k < n; k++)
                    {
                        Vector3 seg = _ptsBuffer[k] - anchor;
                        if (seg.magnitude < segMin) continue;
                        Vector3 dir = seg.normalized;
                        if (prevDir.sqrMagnitude > 0.5f)
                            turnSum += Vector3.Angle(prevDir, dir);
                        prevDir = dir;
                        anchor = _ptsBuffer[k];
                    }

                    metrics = $"Path:{totalPath:F2}m Curve:{turnSum:F0} deg";
                    if (totalPath < r.minDistance) { failReason = $"path < {r.minDistance:F2}m"; return false; }
                    if (turnSum < r.minAngleDegrees) { failReason = $"curve < {r.minAngleDegrees:F0} deg"; return false; }
                    return true;
                }

            case MotionType.ZigZagZ:
                {
                    int phase = 0; // 0: top bar -> 1: down-left diagonal -> 2: bottom bar -> 3: OK
                    float segMin = r.minDistance;
                    Vector3 minXPt = _ptsBuffer[0];
                    Vector3 topRight = _ptsBuffer[0];
                    Vector3 bottomLeft = _ptsBuffer[0];

                    for (int k = 1; k < n; k++)
                    {
                        Vector3 p = _ptsBuffer[k];
                        if (phase == 0)
                        {
                            if (p.x < minXPt.x) minXPt = p;
                            float dx = p.x - minXPt.x;
                            if (dx >= segMin && Mathf.Abs(p.y - minXPt.y) <= dx * 0.85f)
                            {
                                phase = 1;
                                topRight = p;
                            }
                        }
                        else if (phase == 1)
                        {
                            if (p.x > topRight.x && p.y >= topRight.y - 0.025f) topRight = p;
                            if (p.x - topRight.x <= -segMin * 0.7f && p.y - topRight.y <= -segMin * 0.7f)
                            {
                                phase = 2;
                                bottomLeft = p;
                            }
                        }
                        else if (phase == 2)
                        {
                            if (p.x < bottomLeft.x && p.y <= bottomLeft.y + 0.025f) bottomLeft = p;
                            float dx = p.x - bottomLeft.x;
                            if (dx >= segMin && Mathf.Abs(p.y - bottomLeft.y) <= dx * 0.85f)
                            {
                                phase = 3;
                                break;
                            }
                        }
                    }

                    metrics = $"Z Phase:{phase}/3 Path:{totalPath:F2}m";
                    if (phase < 3)
                    {
                        failReason = phase == 0 ? "top-right stroke" : (phase == 1 ? "down-left diagonal" : "bottom-right stroke");
                        return false;
                    }
                    return true;
                }
        }

        return false;
    }

    private Vector3 GetPoint(in MotionSample s, TrackPoint tp)
    {
        switch (tp)
        {
            case TrackPoint.Wrist: return s.wrist;
            case TrackPoint.PalmCenter: return s.palm;
            case TrackPoint.ThumbTip: return s.thumbTip;
            case TrackPoint.IndexTip: return s.indexTip;
            case TrackPoint.MiddleTip: return s.middleTip;
            case TrackPoint.PinkyTip: return s.pinkyTip;
            default: return s.wrist;
        }
    }

    private bool CheckRange(SimpleHandDetector.RangeSetting s, float val, ref int count)
    {
        if (!s.use) return true;
        count++;
        return val >= Mathf.Min(s.min, s.max) && val <= Mathf.Max(s.min, s.max);
    }

    private bool CheckDist(SimpleHandDetector.DistSetting s, float val, ref int count)
    {
        if (!s.use) return true;
        count++;
        return val >= Mathf.Min(s.min, s.max) && val <= Mathf.Max(s.min, s.max);
    }

    private bool CheckDir(SimpleHandDetector.DirectionTarget target, float maxAngle, Vector3 dir, ref int count)
    {
        if (target == SimpleHandDetector.DirectionTarget.Any) return true;
        count++;
        if (dir.sqrMagnitude < 0.0001f) return false;

        float angle;
        if (target == SimpleHandDetector.DirectionTarget.Horizontal)
        {
            angle = Mathf.Asin(Mathf.Clamp01(Mathf.Abs(dir.y))) * Mathf.Rad2Deg;
        }
        else
        {
            Vector3 refDir;
            switch (target)
            {
                case SimpleHandDetector.DirectionTarget.Up: refDir = Vector3.up; break;
                case SimpleHandDetector.DirectionTarget.Down: refDir = Vector3.down; break;
                case SimpleHandDetector.DirectionTarget.Forward: refDir = Vector3.forward; break;
                case SimpleHandDetector.DirectionTarget.Backward: refDir = Vector3.back; break;
                case SimpleHandDetector.DirectionTarget.Left: refDir = Vector3.left; break;
                case SimpleHandDetector.DirectionTarget.Right: refDir = Vector3.right; break;
                default: refDir = Vector3.up; break;
            }
            angle = Vector3.Angle(dir, refDir);
        }
        return angle <= maxAngle;
    }

    private void EnsureRuleArrays()
    {
        if (_poseHoldTime.Length == rules.Count) return;
        _poseHoldTime = new float[rules.Count];
        _poseGraceLeft = new float[rules.Count];
        _poseStartTime = new float[rules.Count];
        for (int i = 0; i < _poseStartTime.Length; i++)
            _poseStartTime[i] = Time.time;
    }

    private void ResetPoseTimers()
    {
        for (int i = 0; i < _poseHoldTime.Length; i++)
        {
            _poseHoldTime[i] = 0f;
            _poseGraceLeft[i] = 0f;
            _poseStartTime[i] = Time.time;
        }
    }

    private static SimpleHandDetector.RangeSetting Curl(float min, float max) =>
        new SimpleHandDetector.RangeSetting { use = true, min = min, max = max };

    private static SimpleHandDetector.DistSetting Dist(float min, float max) =>
        new SimpleHandDetector.DistSetting { use = true, min = min, max = max };

    private static List<DynamicGestureRule> CreateDefaultRules()
    {
        return new List<DynamicGestureRule>
        {
            new DynamicGestureRule
            {
                letterName = "Z",
                priority = 10,
                indexCurl = Curl(0f, 0.35f),
                middleCurl = Curl(0.60f, 1f),
                ringCurl = Curl(0.60f, 1f),
                pinkyCurl = Curl(0.60f, 1f),
                indexDirection = SimpleHandDetector.DirectionTarget.Horizontal,
                maxDirectionAngle = 55f,
                trackPoint = TrackPoint.IndexTip,
                motion = MotionType.ZigZagZ,
                windowDuration = 1.4f,
                minPoseHoldBeforeTrigger = 0.12f,
                minDistance = 0.04f
            },
            new DynamicGestureRule
            {
                letterName = "J",
                priority = 8,
                useStaticLetterMatch = true,
                requiredStaticLetter = "I",
                trackPoint = TrackPoint.PinkyTip,
                motion = MotionType.Circle,
                windowDuration = 1.1f,
                minPoseHoldBeforeTrigger = 0.12f,
                minDistance = 0.05f,
                minAngleDegrees = 200f
            },
            new DynamicGestureRule
            {
                letterName = "V",
                priority = 7,
                useStaticLetterMatch = true,
                requiredStaticLetter = "U",
                trackPoint = TrackPoint.Wrist,
                motion = MotionType.LateralWave,
                windowDuration = 1.0f,
                minPoseHoldBeforeTrigger = 0.12f,
                minDistance = 0.035f,
                minReversals = 2
            },
            new DynamicGestureRule
            {
                letterName = "W",
                priority = 7,
                indexCurl = Curl(0f, 0.35f),
                middleCurl = Curl(0f, 0.35f),
                ringCurl = Curl(0f, 0.35f),
                pinkyCurl = Curl(0.60f, 1f),
                indexToMiddleTip = Dist(0.25f, 2f),
                middleToRingTip = Dist(0.25f, 2f),
                handDirection = SimpleHandDetector.DirectionTarget.Up,
                maxDirectionAngle = 55f,
                trackPoint = TrackPoint.Wrist,
                motion = MotionType.LateralWave,
                windowDuration = 1.0f,
                minPoseHoldBeforeTrigger = 0.12f,
                minDistance = 0.035f,
                minReversals = 2
            },
            new DynamicGestureRule
            {
                letterName = "H",
                priority = 6,
                indexCurl = Curl(0f, 0.38f),
                middleCurl = Curl(0f, 0.38f),
                ringCurl = Curl(0.60f, 1f),
                pinkyCurl = Curl(0.60f, 1f),
                thumbToPinkyBase = Dist(0.95f, 2f),
                requireNearFace = true,
                maxDistanceToFace = 0.35f,
                trackPoint = TrackPoint.IndexTip,
                motion = MotionType.SmallArc,
                windowDuration = 0.8f,
                minPoseHoldBeforeTrigger = 0.12f,
                minDistance = 0.035f,
                minAngleDegrees = 35f
            },
            new DynamicGestureRule
            {
                letterName = "Q",
                priority = 5,
                indexCurl = Curl(0f, 0.38f),
                middleCurl = Curl(0f, 0.38f),
                ringCurl = Curl(0f, 0.38f),
                pinkyCurl = Curl(0f, 0.38f),
                thumbToIndexTip = Dist(0f, 0.55f),
                handDirection = SimpleHandDetector.DirectionTarget.Horizontal,
                maxDirectionAngle = 45f,
                trackPoint = TrackPoint.Wrist,
                motion = MotionType.HorizontalLine,
                windowDuration = 0.8f,
                minPoseHoldBeforeTrigger = 0.12f,
                minDistance = 0.07f,
                minStraightness = 0.65f
            },
            new DynamicGestureRule
            {
                // Separated from G by requiring the index finger to curl into a hook during the stroke
                letterName = "X",
                priority = 5,
                indexCurl = Curl(0f, 0.65f),
                middleCurl = Curl(0.60f, 1f),
                ringCurl = Curl(0.60f, 1f),
                pinkyCurl = Curl(0.60f, 1f),
                indexDirection = SimpleHandDetector.DirectionTarget.Horizontal,
                maxDirectionAngle = 55f,
                trackPoint = TrackPoint.IndexTip,
                motion = MotionType.DownArc,
                windowDuration = 0.7f,
                minPoseHoldBeforeTrigger = 0.12f,
                minDistance = 0.03f,
                minIndexCurlIncrease = 0.12f
            },
            new DynamicGestureRule
            {
                letterName = "G",
                priority = 4,
                indexCurl = Curl(0f, 0.35f),
                middleCurl = Curl(0.60f, 1f),
                ringCurl = Curl(0.60f, 1f),
                pinkyCurl = Curl(0.60f, 1f),
                indexDirection = SimpleHandDetector.DirectionTarget.Horizontal,
                maxDirectionAngle = 55f,
                trackPoint = TrackPoint.IndexTip,
                motion = MotionType.DownArc,
                windowDuration = 0.7f,
                minPoseHoldBeforeTrigger = 0.12f,
                minDistance = 0.055f,
                minIndexCurlIncrease = 0f
            },
            new DynamicGestureRule
            {
                letterName = "Y",
                priority = 4,
                indexCurl = Curl(0.60f, 1f),
                middleCurl = Curl(0.60f, 1f),
                ringCurl = Curl(0.60f, 1f),
                pinkyCurl = Curl(0.25f, 0.85f),
                handDirection = SimpleHandDetector.DirectionTarget.Up,
                maxDirectionAngle = 55f,
                trackPoint = TrackPoint.PinkyTip,
                motion = MotionType.SmallArc,
                windowDuration = 0.8f,
                minPoseHoldBeforeTrigger = 0.12f,
                minDistance = 0.03f,
                minAngleDegrees = 40f
            }
        };
    }
    public bool HasRuleFor(string letter)
    {
        foreach (var r in rules)
            if (r != null && string.Equals(r.letterName, letter, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public void DebugTrigger(string letter)
    {
        liveDynamicLetter = letter;
        _latchTimer = outputHoldDuration;
        _cooldownTimer = triggerCooldown;
        TriggerCounter++;
    }
}