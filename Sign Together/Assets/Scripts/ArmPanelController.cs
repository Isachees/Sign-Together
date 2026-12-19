using UnityEngine;

public class ArmPanelController : MonoBehaviour
{
    [Header("Referencias")]
    [SerializeField] private Transform wrist;
    [SerializeField] private Transform head;
    [SerializeField] private GameObject panel;

    [Header("PosiciÛn en el brazo")]
    [SerializeField] private Vector3 localOffset = new Vector3(0f, 0.05f, -0.12f);

    [Header("DetecciÛn de giro de brazo")]
    [SerializeField] private Vector3 watchAxisLocal = Vector3.up;
    [SerializeField] private float showAngle = 40f;
    [SerializeField] private float hideAngle = 60f;
    [SerializeField] private float holdTime = 0.2f;
    [SerializeField] private float maxDistance = 0.8f;

    [Header("Debug")]
    [SerializeField] private bool debugLogs = true;
    [SerializeField] private bool showOnScreenDebug = true;
    [SerializeField] private bool drawGizmos = true;

    private bool visible;
    private float lookTimer;
    private float currentAngle;

    void Start()
    {
        if (panel != null) panel.SetActive(false);
        if (wrist == null || head == null)
            Debug.LogError("[Chuleta] Falta asignar 'wrist' y/o 'head'.", this);
    }

    void LateUpdate()
    {
        if (wrist == null || head == null || panel == null) return;

        transform.position = wrist.TransformPoint(localOffset);
        Vector3 toPanel = transform.position - head.position;
        if (toPanel.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(toPanel, Vector3.up);

        Vector3 watchDir = wrist.TransformDirection(watchAxisLocal).normalized;
        Vector3 toHead = head.position - wrist.position;
        float dist = toHead.magnitude;
        currentAngle = Vector3.Angle(watchDir, toHead.normalized);
        bool close = dist <= maxDistance;

        if (!visible)
        {
            if (close && currentAngle < showAngle)
            {
                lookTimer += Time.deltaTime;
                if (lookTimer >= holdTime) SetVisible(true);
            }
            else lookTimer = 0f;
        }
        else
        {
            if (!close || currentAngle > hideAngle) SetVisible(false);
        }
    }

    void SetVisible(bool value)
    {
        visible = value;
        lookTimer = 0f;
        panel.SetActive(value);
        if (debugLogs)
            Debug.Log($"[Chuleta] {(value ? "VISIBLE" : "OCULTO")} (·ngulo {currentAngle:F0}∞)", this);
    }

    void OnGUI()
    {
        if (!showOnScreenDebug) return;
        GUI.Box(new Rect(10, 10, 330, 80),
            $"DEBUG CHULETA\n¡ngulo brazo-cara: {currentAngle:F0}∞\nMostrar < {showAngle}∞ | Ocultar > {hideAngle}∞\nPanel visible: {visible}");
    }

    void OnDrawGizmos()
    {
        if (!drawGizmos || wrist == null) return;
        Vector3 watchDir = wrist.TransformDirection(watchAxisLocal).normalized;
        Gizmos.color = visible ? Color.green : Color.red;
        Gizmos.DrawRay(wrist.position, watchDir * 0.2f);
        Gizmos.DrawWireSphere(wrist.position, 0.02f);
        if (head != null)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(wrist.position, head.position);
        }
    }
}