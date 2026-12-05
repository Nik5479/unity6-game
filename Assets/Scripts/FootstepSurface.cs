/// <summary>
/// THE FORGOTTEN VILLAGE — footstep surface kinds (Phase 9).
///
/// Decided by AudioManager.SurfaceAt(Vector3) from the position:
/// Mud = open ground / fields, Lane = the packed-dirt/stone lanes
/// and the chowk, Wood = indoors (inside the player house).
/// The footstep clips are the same two for every surface — only
/// pitch/volume vary (see AudioManager.PlayFootstep).
/// </summary>
public enum FootstepSurface
{
    Mud,
    Lane,
    Wood
}
