// These mirror Penumbra.Api's enums. The namespace and names match Penumbra.Api on purpose:
// Dalamud's IPC converts arguments between plugins by type name, so an event that Penumbra raises
// with Penumbra.Api.Enums.ChangedItemType can be received here without referencing Penumbra.Api.

namespace Penumbra.Api.Enums;

public enum ChangedItemType
{
    None          = 0,
    Item          = 1,
    Action        = 2,
    Customization = 3,
    ItemOffhand   = 4,
    Unknown       = 5,
    Emote         = 6,
    Model         = 7,
}

public enum PenumbraApiEc
{
    Success                      = 0,
    NothingChanged               = 1,
    CollectionMissing            = 2,
    ModMissing                   = 3,
    OptionGroupMissing           = 4,
    OptionMissing                = 5,
    CharacterCollectionExists    = 6,
    LowerPriority                = 7,
    InvalidGamePath              = 8,
    FileMissing                  = 9,
    InvalidManipulation          = 10,
    InvalidArgument              = 11,
    PathRenameFailed             = 12,
    CollectionExists             = 13,
    AssignmentCreationDisallowed = 14,
    AssignmentDeletionDisallowed = 15,
    InvalidIdentifier            = 16,
    SystemDisposed               = 17,
    AssignmentDeletionFailed     = 18,
    TemporarySettingDisallowed   = 19,
    TemporarySettingImpossible   = 20,
    InvalidCredentials           = 21,
    CollectionInactive           = 22,
    UnknownError                 = 255,
}
