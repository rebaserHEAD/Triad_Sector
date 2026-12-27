using Robust.Shared.GameStates;
using Robust.Shared.Network;

namespace Content.Shared._Triad.ContrabandPermit;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ContrabandPermitItemComponent : Component
{
    /// <summary>
    /// The name of the permit owner. Used for networking the name for prediction purposes.
    /// </summary>
    [DataField, AutoNetworkedField]
    public string PermitOwnerName = string.Empty;

    /// <summary>
    /// The user ID of the account the permit was issued to. Ensures that players cannot save anything but their own permits.
    /// </summary>
    [DataField]
    public NetUserId? PermitOwnerAccount;

    [DataField, AutoNetworkedField]
    public string PermitReason = string.Empty;

    /// <summary>
    /// The UID of the permit owner. Session-local, re-stamped when a ship is retrieved or imported
    /// for the character the permit was issued to.
    /// </summary>
    [AutoNetworkedField, ViewVariables]
    public EntityUid? PermitOwner;

    /// <summary>
    /// The sector service record key of the permit item. Will almost always be the humanoid view of the permit owner, unless the permit owner doesn't have a humanoid view.
    /// Not serialized.
    /// </summary>
    [ViewVariables]
    public NetEntity? PermitRecordKey;

    /// <summary>
    /// The mind of the permit owner. Used for checking if a permitted item should stay or be seized on a saved ship.
    /// Session-local, re-stamped when a ship is retrieved or imported for the character the permit
    /// was issued to; never serialized.
    /// </summary>
    [ViewVariables]
    public EntityUid? PermitOwnerMind;

    /// <summary>
    /// Flavor RP date of whenever the contraband permit was granted.
    /// </summary>
    [DataField, AutoNetworkedField]
    public string DateGranted = string.Empty;
}
