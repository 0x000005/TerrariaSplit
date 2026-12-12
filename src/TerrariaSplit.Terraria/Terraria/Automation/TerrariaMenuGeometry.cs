using System.Drawing;

namespace TerrariaSplit.Terraria.Automation;

public readonly record struct TerrariaMenuGeometry(
    float Scale,
    float LogicalWidth,
    float LogicalHeight,
    TerrariaMenuProfile Profile)
{
    // Fixed geometry belongs to the legacy 1.4.4 menus. Newer versions use observed UI elements.
    private const float CharacterOuterTop = 220f;
    private const float CharacterOuterWidth = 500f;
    private const float CharacterPanelTop = 50f;
    private const float CharacterTopPadding = 4f;
    private const float CharacterCategoryLeft = -240f;
    private const float CharacterCategorySpacing = 48f;
    private const float CharacterCategorySize = 44f;
    private const float CharacterMiddleTop = 56f;
    private const float CharacterMiddleHeight = 160f;
    private const float CharacterMiddlePaddingTop = 3f;
    private const float CharacterInfoBottomSectionOffset = 50f;
    private const float WorldOuterTop = 152f;
    private const float WorldPanelTop = 50f;
    private const float WorldContentPaddingTop = 8f;
    private const float WorldInfoHorizontalPadding = 10f;
    private const float WorldOptionHeight = 34f;
    private const float WorldOptionFirstTop = 94f;
    private const float WorldOptionRowSpacing = 48f;

    public static TerrariaMenuGeometry From(Size clientSize, TerrariaMenuProfile profile)
    {
        return From(clientSize, profile, TerrariaMenuProfile.IsMainMenuUpscaleDisabled());
    }

    internal static TerrariaMenuGeometry From(
        Size clientSize,
        TerrariaMenuProfile profile,
        bool mainMenuUpscaleDisabled)
    {
        // Terraria's PreDrawMenu scales menu UI up to a logical 900px height unless disabled in config.
        float scale = GetMainMenuScale(clientSize.Height, mainMenuUpscaleDisabled);
        if (string.IsNullOrWhiteSpace(profile.Name)) throw new ArgumentException("A selected menu implementation is required.", nameof(profile));
        return new TerrariaMenuGeometry(scale, clientSize.Width / scale, clientSize.Height / scale, profile);
    }

    public Point MainMenuSinglePlayer()
    {
        return ToClient(LogicalWidth / 2f, 245f);
    }

    public Point SelectMenuNewButton()
    {
        float outerWidth = GetSelectListOuterWidth();
        return ToClient(LogicalWidth / 2f + outerWidth / 4f + 5f, LogicalHeight - 70f);
    }

    public Point CreatePlayerButton()
    {
        return ToClient(LogicalWidth / 2f + 130f, 534f);
    }

    public Point VirtualKeyboardSubmitButton()
    {
        return ToClient(LogicalWidth / 2f, 350f);
    }

    public Point CharacterTemplateCategoryButton()
    {
        return ToClient(LogicalWidth / 2f - 170f, 294f);
    }

    public Point CharacterInfoCategoryButton()
    {
        return CharacterCategoryButton(categoryId: 0);
    }

    public Point CharacterTemplatePasteButton()
    {
        return ToClient(LogicalWidth / 2f, 461f);
    }

    public Point PlayerDifficultyButton(string playerDifficulty)
    {
        int difficultyIndex = AutoCreatePlayerDifficulty.Normalize(playerDifficulty) switch
        {
            AutoCreatePlayerDifficulty.Journey => 0,
            AutoCreatePlayerDifficulty.Mediumcore => 2,
            AutoCreatePlayerDifficulty.Hardcore => 3,
            _ => 1
        };

        float middleInnerTop = CharacterOuterTop + CharacterPanelTop + CharacterMiddleTop + CharacterMiddlePaddingTop;
        float middleInnerHeight = CharacterMiddleHeight - CharacterMiddlePaddingTop;
        float difficultyContainerHeight = middleInnerHeight - CharacterInfoBottomSectionOffset;
        float difficultyTop = middleInnerTop + CharacterInfoBottomSectionOffset;
        float buttonHeight = difficultyContainerHeight / 4f;
        float y = difficultyTop + buttonHeight * (difficultyIndex + 0.5f);
        return ToClient(LogicalWidth / 2f - 146f, y);
    }

    public Point PlayerDifficultyMenuButton()
    {
        return CharacterInfoCategoryButton();
    }

    public Point CreateWorldButton()
    {
        return ToClient(LogicalWidth / 2f + 130f, 534f);
    }

    public Point WorldSizeButton(string worldSize)
    {
        int index = AutoCreateWorldSize.Normalize(worldSize) switch
        {
            AutoCreateWorldSize.Small => 0,
            AutoCreateWorldSize.Large => 2,
            _ => 1
        };
        return WorldOptionButton(index, optionCount: 3, pixelWidthReduction: 8f, row: 0);
    }

    public Point WorldDifficultyButton(string worldDifficulty)
    {
        int index = AutoCreateWorldDifficulty.Normalize(worldDifficulty) switch
        {
            AutoCreateWorldDifficulty.Journey => 0,
            AutoCreateWorldDifficulty.Expert => 2,
            AutoCreateWorldDifficulty.Master => 3,
            _ => 1
        };
        return WorldOptionButton(index, optionCount: 4, pixelWidthReduction: 3f, row: 1);
    }

    public Point WorldEvilButton(string worldEvil)
    {
        int index = AutoCreateWorldEvil.Normalize(worldEvil) switch
        {
            AutoCreateWorldEvil.Corruption => 1,
            AutoCreateWorldEvil.Crimson => 2,
            _ => 0
        };
        return WorldOptionButton(index, optionCount: 3, pixelWidthReduction: 8f, row: 2);
    }

    public Point WorldAdvancedSeedButton()
    {
        return ToClient(LogicalWidth / 2f - 220f, 274f);
    }

    public Point WorldSeedFieldButton()
    {
        // UIWorldCreation: the 40px advanced button is followed by a 348px seed
        // field, while the 84px preview occupies the right side.
        return ToClient(LogicalWidth / 2f - 22f, 274f);
    }

    public Point PlayerPlayButton(int listIndex)
    {
        float outerWidth = GetSelectListOuterWidth();
        float left = LogicalWidth / 2f - outerWidth / 2f;
        float itemTop = 232f + listIndex * 101f;
        return ToClient(left + 33f, itemTop + 79f);
    }

    private Point WorldOptionButton(int index, int optionCount, float pixelWidthReduction, int row)
    {
        float infoWidth = 500f - WorldInfoHorizontalPadding * 2f;
        float buttonWidth = infoWidth / optionCount - pixelWidthReduction;
        float hAlign = optionCount == 1 ? 0f : (float)index / (optionCount - 1);
        float infoLeft = LogicalWidth / 2f - infoWidth / 2f;
        float buttonLeft = infoLeft + infoWidth * hAlign - buttonWidth * hAlign;
        float x = buttonLeft + buttonWidth / 2f;
        float infoTop = WorldOuterTop + WorldPanelTop + WorldContentPaddingTop;
        float y = infoTop + WorldOptionFirstTop + WorldOptionRowSpacing * row + WorldOptionHeight / 2f;
        return ToClient(x, y);
    }

    private Point CharacterCategoryButton(int categoryId)
    {
        // UICharacterCreation.MakeCategoriesBar sets a 44px UIColoredImageButton's
        // left edge to (-240 + id * 48, 50%) inside the 500px top container.
        float topContainerLeft = LogicalWidth / 2f - CharacterOuterWidth / 2f;
        float buttonLeft = topContainerLeft + CharacterOuterWidth / 2f +
            CharacterCategoryLeft + categoryId * CharacterCategorySpacing;
        float buttonTop = CharacterOuterTop + CharacterPanelTop + CharacterTopPadding;
        return ToClient(
            buttonLeft + CharacterCategorySize / 2f,
            buttonTop + CharacterCategorySize / 2f);
    }

    private Point ToClient(float logicalX, float logicalY)
    {
        return new Point(
            (int)Math.Round(logicalX * Scale),
            (int)Math.Round(logicalY * Scale));
    }

    private float GetSelectListOuterWidth()
    {
        return Math.Min(LogicalWidth * 0.8f, 650f);
    }

    private static float GetMainMenuScale(int clientHeight, bool mainMenuUpscaleDisabled)
    {
        if (mainMenuUpscaleDisabled)
        {
            return 1f;
        }

        return Math.Max(1f, clientHeight / 900f);
    }
}
