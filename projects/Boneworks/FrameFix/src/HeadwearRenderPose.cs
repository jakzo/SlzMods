using StressLevelZero.Props.Weapons;
using StressLevelZero.Rig;
using UnityEngine;

namespace Sst.BoneworksFrameFix;

// ControllerRig aligns the tracked head to the physics head after each
// tick. Replacing the predicted HMD position shifts the eye relative to
// the skull. Compensate only for that translation during VR rendering.
internal sealed class HeadwearRenderPose {
  private HandWeaponSlotReciever _slot;
  private Transform _trackingParent;
  private Vector3 _offset;
  private float _nextSearch;
  private Camera _rendering;
  private Transform _item, _parent;
  private Vector3 _localPosition;

  public void BeginTick() {
    Restore();
    _trackingParent = null;
  }

  public void RecordOffset(Transform trackingParent, Vector3 offset) {
    _trackingParent = trackingParent;
    _offset = offset;
  }

  public void FindSlot() {
    Restore();
    if (_slot || Time.realtimeSinceStartup < _nextSearch)
      return;
    _nextSearch = Time.realtimeSinceStartup + 1f;
    var rig = Object.FindObjectOfType<RigManager>();
    if (!rig || !rig.gameWorldSkeletonRig)
      return;
    var skeleton = rig.gameWorldSkeletonRig;
    foreach (var slot in skeleton.GetComponentsInChildren<HandWeaponSlotReciever>()) {
      if (!slot || slot.slotType != WeaponSlot.SlotType.HEAD)
        continue;
      _slot = slot;
      break;
    }
  }

  public void BeforeRender(Camera camera) {
    if (!_slot || !_trackingParent || !camera || !camera.stereoEnabled ||
        _slot.isInUIMode)
      return;
    var host = _slot.m_WeaponHost;
    if (!host || host.isAttached || host.isPulling)
      return;
    if (!camera.transform.IsChildOf(_trackingParent))
      return;
    Restore();
    var item = host.transform;
    var parent = _slot.enableUpdateVolume ? _slot.transform.parent : _slot.transform;
    if (!parent || item.parent != parent)
      return;

    _localPosition = item.localPosition;
    _parent = parent;
    _item = item;
    _rendering = camera;
    // Use the final rig orientation and scale after locomotion and turns.
    // Never cancel vanilla rotation lag or the game's own head motion.
    item.position += _trackingParent.TransformVector(_offset);
  }

  public void AfterRender(Camera camera) {
    if (_rendering == camera)
      Restore();
  }

  public void Restore() {
    if (ReferenceEquals(_item, null))
      return;
    var item = _item;
    _item = null;
    _rendering = null;
    if (item && _parent && item.parent == _parent && _slot &&
        _slot.m_WeaponHost && _slot.m_WeaponHost.transform == item) {
      item.localPosition = _localPosition;
    }
    _parent = null;
  }

  public void Reset() {
    Restore();
    _slot = null;
    _trackingParent = null;
    _nextSearch = 0;
  }
}
