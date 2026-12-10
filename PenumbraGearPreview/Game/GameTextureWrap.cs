using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;

namespace PenumbraGearPreview.Game;

/// <summary>
/// Lets Dalamud's texture tools read one of the game's own textures (the Try On render): wraps its shader resource view
/// and holds a COM reference on it for as long as the wrap lives, so the game can't free it mid-copy.
/// </summary>
internal sealed unsafe class GameTextureWrap : IDalamudTextureWrap
{
    private nint view;

    public GameTextureWrap(nint shaderResourceView, int width, int height)
    {
        view   = shaderResourceView;
        Width  = width;
        Height = height;
        AddRef(view);
    }

    public ImTextureID Handle
        => new((void*)view);

    public int Width { get; }

    public int Height { get; }

    public Vector2 Size
        => new(Width, Height);

    public IDalamudTextureWrap CreateWrapSharingLowLevelResource()
        => new GameTextureWrap(view, Width, Height);

    public void Dispose()
    {
        var v = view;
        view = 0;
        if (v != 0)
            Release(v);
    }

    // IUnknown: slot 1 is AddRef, slot 2 is Release.
    private static uint AddRef(nint unknown)
        => ((delegate* unmanaged<nint, uint>)(*(nint**)unknown)[1])(unknown);

    private static uint Release(nint unknown)
        => ((delegate* unmanaged<nint, uint>)(*(nint**)unknown)[2])(unknown);
}
