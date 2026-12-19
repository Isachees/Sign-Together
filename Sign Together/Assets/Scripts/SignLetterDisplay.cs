using UnityEngine;
using TMPro;

public class SignLetterDisplay : MonoBehaviour
{
    [Header("Detection")]
    [SerializeField] private SimpleHandDetector handDetector;
    [SerializeField] private DynamicHandDetector dynamicDetector;

    [Header("Display Output (choose one or both)")]
    [SerializeField] private TMP_Text tmpText;
    [SerializeField] private TextMesh legacyText3D;

    [Header("Behavior")]
    [SerializeField] private string emptySymbol = "...";
    [Tooltip("Minimum time a letter stays on screen before returning to empty (avoids flicker).")]
    [SerializeField] private float holdDuration = 0.25f;
    [Tooltip("If enabled, appends letters to form a word instead of replacing the current letter.")]
    [SerializeField] private bool buildWord = false;
    [SerializeField] private int maxWordLength = 16;
    [Tooltip("Seconds without detecting a letter before clearing the word (only when buildWord is enabled).")]
    [SerializeField] private float clearWordAfterSeconds = 2.5f;
    [Tooltip("Ignore static letters briefly after a dynamic gesture ends (prevents appending the base pose in buildWord mode).")]
    [SerializeField] private float staticIgnoreAfterDynamic = 0.35f;

    [Header("Billboard (optional for VR)")]
    [SerializeField] private bool faceCamera = true;
    [SerializeField] private Vector3 positionOffset = Vector3.zero;
    [SerializeField] private Transform followTarget;

    private string _lastStableLetter = "";
    private string _currentWord = "";
    private float _lastDetectionTime;
    private float _lastWordActivityTime;
    private float _ignoreStaticUntil;
    private int _lastDynamicTrigger;

    private void Awake()
    {
        if (handDetector == null)
            handDetector = GetComponent<SimpleHandDetector>();

        if (dynamicDetector == null && handDetector != null)
            dynamicDetector = handDetector.GetComponent<DynamicHandDetector>();

        if (dynamicDetector == null)
            dynamicDetector = GetComponent<DynamicHandDetector>();

        SetDisplayText(emptySymbol);
    }

    private void Update()
    {
        if (dynamicDetector != null && dynamicDetector.HasDynamicLetter)
        {
            string dynLetter = dynamicDetector.ActiveDynamicLetter;
            _lastDetectionTime = Time.time;
            _lastWordActivityTime = Time.time;
            _ignoreStaticUntil = Time.time + staticIgnoreAfterDynamic;

            if (buildWord)
            {
                if (dynamicDetector.TriggerCounter != _lastDynamicTrigger)
                {
                    _lastDynamicTrigger = dynamicDetector.TriggerCounter;
                    _lastStableLetter = dynLetter;
                    AppendLetter(dynLetter);
                }
                SetDisplayText(_currentWord);
            }
            else
            {
                _lastDynamicTrigger = dynamicDetector.TriggerCounter;
                _lastStableLetter = dynLetter;
                SetDisplayText(dynLetter);
            }

            UpdateTransform();
            return;
        }

        if (buildWord && Time.time < _ignoreStaticUntil)
        {
            UpdateTransform();
            return;
        }

        string detected = GetStaticLetter();
        bool hasValidLetter = !string.IsNullOrEmpty(detected) && detected != emptySymbol;

        if (hasValidLetter)
        {
            _lastDetectionTime = Time.time;
            _lastWordActivityTime = Time.time;

            if (buildWord)
            {
                if (detected != _lastStableLetter)
                {
                    _lastStableLetter = detected;
                    AppendLetter(detected);
                }
                SetDisplayText(_currentWord);
            }
            else
            {
                _lastStableLetter = detected;
                SetDisplayText(detected);
            }
        }
        else
        {
            if (buildWord)
            {
                if (!string.IsNullOrEmpty(_currentWord) && Time.time - _lastWordActivityTime >= clearWordAfterSeconds)
                {
                    _currentWord = "";
                    _lastStableLetter = "";
                    SetDisplayText(emptySymbol);
                }
            }
            else if (Time.time - _lastDetectionTime >= holdDuration)
            {
                _lastStableLetter = "";
                SetDisplayText(emptySymbol);
            }
        }

        UpdateTransform();
    }

    private string GetStaticLetter()
    {
        if (handDetector != null)
            return NormalizeLetter(handDetector.CurrentLetter);

        if (dynamicDetector != null)
            return NormalizeLetter(dynamicDetector.CurrentLetter);

        return emptySymbol;
    }

    private string NormalizeLetter(string value)
    {
        if (string.IsNullOrEmpty(value) || value == "..." || value == emptySymbol)
            return emptySymbol;

        return value;
    }

    private void AppendLetter(string letter)
    {
        if (_currentWord.Length >= maxWordLength)
            _currentWord = _currentWord.Substring(1);

        _currentWord += letter;
    }

    private void SetDisplayText(string value)
    {
        if (tmpText != null && tmpText.text != value)
            tmpText.text = value;

        if (legacyText3D != null && legacyText3D.text != value)
            legacyText3D.text = value;
    }

    private void UpdateTransform()
    {
        if (followTarget != null)
            transform.position = followTarget.position + positionOffset;

        if (faceCamera && Camera.main != null)
        {
            Vector3 direction = transform.position - Camera.main.transform.position;
            if (direction.sqrMagnitude > 0.0001f)
                transform.rotation = Quaternion.LookRotation(direction);
        }
    }

    public void ClearWord()
    {
        _currentWord = "";
        _lastStableLetter = "";
        _ignoreStaticUntil = 0f;
        SetDisplayText(emptySymbol);
    }
}