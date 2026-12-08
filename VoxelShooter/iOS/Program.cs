using Foundation;
using UIKit;

namespace VoxelShooter.iOS
{
    /// <summary>
    /// Both the application delegate and the window scene delegate (the scene lifecycle is required from iOS 27).
    /// </summary>
    [Register("AppDelegate")]
    internal class Program : UIResponder, IUIApplicationDelegate, IUIWindowSceneDelegate
    {
        // Static because iOS makes a new delegate for each scene, and the game must outlive them.
        private static VoxelShooterGame game;

        static void Main(string[] args)
        {
            UIApplication.Main(args, null, typeof(Program));
        }

        public UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options)
        {
            var configuration = new UISceneConfiguration("Default Configuration", connectingSceneSession.Role);
            configuration.DelegateType = typeof(Program);
            return configuration;
        }

        /// <summary>
        /// Starts the game once the window scene connects.
        /// </summary>
        public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
        {
            if (scene is not UIWindowScene windowScene)
                return;

            bool firstRun = game == null;
            if (firstRun)
                game = new VoxelShooterGame();

            // MonoGame creates its window without a scene, and a window without one is never shown.
            game.Services.GetService<UIWindow>().WindowScene = windowScene;

            if (firstRun)
                game.Run();
        }
    }
}
