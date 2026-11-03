namespace MeritMod.UI
{
    /// <summary>Reuse the verified PNG loader for locally painted button backgrounds.</summary>
    public abstract class MeritButtonArtProviderBase : MeritHubArtProviderBase
    {
        protected override string ModuleSubDir { get { return "GUI/Sprites/Buttons"; } }
        protected override string UserSubDir { get { return "MeritMod/Sprites/Buttons"; } }
        protected override string LogPrefix { get { return "[按钮贴图]"; } }
    }

    public class MeritButtonArtWideProvider : MeritButtonArtProviderBase
    {
        protected override string FileName { get { return "button_wide.png"; } }
        protected override string Tag { get { return "横向绘制按钮"; } }
    }

    public class MeritButtonArtSquareProvider : MeritButtonArtProviderBase
    {
        protected override string FileName { get { return "button_square.png"; } }
        protected override string Tag { get { return "方形绘制按钮"; } }
    }
}
