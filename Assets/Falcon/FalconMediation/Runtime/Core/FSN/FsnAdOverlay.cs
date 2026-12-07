using System;
using UnityEngine;
using UnityEngine.UI;

public class FsnAdOverlay : MonoBehaviour
{
    // Bảo hiểm cuối cùng, độc lập với mọi flow: overlay đen đang bật mà không có ad nào trên màn hình quá
    // _MAX_IDLE_SECONDS (hoặc ad báo hiển thị liên tục quá _MAX_AD_ON_SCREEN_SECONDS) thì tự tắt.
    // Watchdog của FsnAdManager (8s) chạy trước và kết thúc flow; lớp này chỉ để chắc chắn không bao giờ kẹt đen.
    private const float _MAX_IDLE_SECONDS = 10f;
    private const float _MAX_AD_ON_SCREEN_SECONDS = 150f;

    /// <summary>Có ad full-screen / FSN native đang hiển thị không (FsnAdManager gán).</summary>
    public static Func<bool> isAdOnScreen;

    private static FsnAdOverlay _instance;
    private Canvas _canvas;
    private Image _overlay;

    private float _idleSeconds;
    private float _onScreenSeconds;

    public static FsnAdOverlay Instance
    {
        get
        {
            if (_instance != null) return _instance;
            var go = new GameObject("FsnAdOverlay");
            _instance = go.AddComponent<FsnAdOverlay>();
            DontDestroyOnLoad(go);
            return _instance;
        }
    }

    /// <summary>Overlay đen đang hiển thị.</summary>
    public bool IsVisible => gameObject.activeSelf;

    private void Awake()
    {
        _canvas = gameObject.AddComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = 990;

        gameObject.AddComponent<CanvasScaler>();
        gameObject.AddComponent<GraphicRaycaster>();

        var overlayGo = new GameObject("BlackPanel");
        overlayGo.transform.SetParent(transform, false);

        _overlay = overlayGo.AddComponent<Image>();
        _overlay.color = Color.black;

        var rect = _overlay.rectTransform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;

        gameObject.SetActive(false);
    }

    private void OnEnable()
    {
        _idleSeconds = 0f;
        _onScreenSeconds = 0f;
    }

    // Chỉ chạy khi overlay đang bật (GameObject inactive thì Update không chạy).
    private void Update()
    {
        // Kẹp dt: frame đầu sau khi app quay lại foreground có unscaledDeltaTime rất lớn.
        var dt = Mathf.Min(Time.unscaledDeltaTime, 0.25f);

        bool adOnScreen;
        try
        {
            adOnScreen = isAdOnScreen != null && isAdOnScreen();
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            adOnScreen = false;
        }

        if (adOnScreen)
        {
            _idleSeconds = 0f;
            _onScreenSeconds += dt;
            if (_onScreenSeconds < _MAX_AD_ON_SCREEN_SECONDS) return;
        }
        else
        {
            _onScreenSeconds = 0f;
            _idleSeconds += dt;
            if (_idleSeconds < _MAX_IDLE_SECONDS) return;
        }

        FsnLog.Error($"[FSN][Overlay][Failsafe] Overlay đen bật quá lâu (adOnScreen={adOnScreen}, " +
                     $"idle={_idleSeconds:F1}s, onScreen={_onScreenSeconds:F1}s) -> tự tắt để game không kẹt.");
        Hide();
    }

    public void Show()
    {
        FsnLog.Log("show overlay");
        gameObject.SetActive(true);
    }

    public void Hide()
    {
        FsnLog.Log("hide overlay");
        gameObject.SetActive(false);
    }
}
