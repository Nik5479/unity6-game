using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Virtual joystick (left side of the screen). Drag the knob;
/// Value is a clamped -1..1 vector, Y up = forward.
/// Attached at runtime by MobileControls to the joystick background.
/// </summary>
public class VirtualJoystick : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler, IPointerExitHandler
{
    public Vector2 Value { get; private set; }

    private RectTransform bg;
    private RectTransform knob;
    // Drag radius in UI px — scaled to the base size by MobileControls
    // (controls redesign 2026-11-07: base 210 -> 140, radius 70 -> 40).
    public float radius = 70f;

    void Awake()
    {
        bg = GetComponent<RectTransform>();
        if (transform.childCount > 0)
        {
            knob = transform.GetChild(0).GetComponent<RectTransform>();
        }
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        OnDrag(eventData);
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (bg == null) return;
        Vector2 local;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(bg, eventData.position, eventData.pressEventCamera, out local))
        {
            return;
        }
        Vector2 v = local / radius;
        if (v.sqrMagnitude > 1f)
        {
            v.Normalize();
        }
        // ROUND 4 WALK: dead zone — a small accidental touch must not
        // move Nilesh (was: any touch > 0.1 mag moved him, and the
        // animator's 0.4 m/s walk threshold meant slow creep played
        // Idle while gliding forward).
        if (v.magnitude < 0.15f)
        {
            v = Vector2.zero;
        }
        Value = v;
        if (knob != null)
        {
            knob.anchoredPosition = v * radius;
        }
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        ResetStick();
    }

    // PHASE 5 M7 (2026-12-04): the joystick never implemented
    // IPointerExitHandler, so a finger sliding OFF the disc left Value
    // stuck at its last drag — Nilesh kept walking after the player let
    // go. PointerExit now resets exactly like PointerUp. OnDisable is a
    // second safety net (component/gameobject disabled mid-drag).
    public void OnPointerExit(PointerEventData eventData)
    {
        ResetStick();
    }

    void OnDisable()
    {
        ResetStick();
    }

    private void ResetStick()
    {
        Value = Vector2.zero;
        if (knob != null)
        {
            knob.anchoredPosition = Vector2.zero;
        }
    }
}
