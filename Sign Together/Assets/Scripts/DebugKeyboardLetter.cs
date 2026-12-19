using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public class DebugKeyboardLetter : MonoBehaviour
{
    [SerializeField] private SimpleHandDetector staticDetector;
    [SerializeField] private DynamicHandDetector dynamicDetector;
    [SerializeField] private SignLetterDisplay display;

    [SerializeField] private float staticHoldDuration = 0.9f; //lenght of the pulsationx

    [SerializeField] private bool enableInBuild = false;

    private float _staticTimer;

    private void Awake()
    {
        if (staticDetector == null) staticDetector = GetComponent<SimpleHandDetector>();
        if (dynamicDetector == null) dynamicDetector = GetComponent<DynamicHandDetector>();
    }

    private void Update()
    {
        if (!Application.isEditor && !enableInBuild) return;

        for (int i = 0; i < 26; i++)
        {
            if (!IsKeyDown(i)) continue;

            string letter = ((char)('A' + i)).ToString();
            bool isDynamic = dynamicDetector != null && dynamicDetector.HasRuleFor(letter);

            if (isDynamic)
            {
                dynamicDetector.DebugTrigger(letter);
            }
            else if (staticDetector != null)
            {
                staticDetector.SetDebugLetter(letter);
                _staticTimer = staticHoldDuration;
            }
        }

        if (_staticTimer > 0f)
        {
            _staticTimer -= Time.deltaTime;
            if (_staticTimer <= 0f && staticDetector != null)
                staticDetector.SetDebugLetter("");
        }

        if (IsClearPressed() && display != null)
            display.ClearWord();
    }

#if ENABLE_INPUT_SYSTEM
    private static bool IsKeyDown(int i) =>
        Keyboard.current != null && Keyboard.current[(Key)((int)Key.A + i)].wasPressedThisFrame;
    private static bool IsClearPressed() =>
        Keyboard.current != null && Keyboard.current.backspaceKey.wasPressedThisFrame;
#else
    private static bool IsKeyDown(int i) => Input.GetKeyDown(KeyCode.A + i);
    private static bool IsClearPressed() => Input.GetKeyDown(KeyCode.Backspace);
#endif
}