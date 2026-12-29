// Version number and the terms everyone agrees to before using the app.
using System;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

// The one place the version is set. The title bar and the file's details both read it.
// Raise it with every update: last number for fixes, middle number for new features.
[assembly: AssemblyVersion("2.5.1.0")]
[assembly: AssemblyFileVersion("2.5.1.0")]
[assembly: AssemblyTitle("AC Server Host")]
[assembly: AssemblyProduct("AC Server Host")]
[assembly: AssemblyDescription("Host and join Assetto Corsa servers with friends")]

namespace AcHost
{
    public static class Terms
    {
        public const int Edition = 2; // raise this when the text changes in a way people should agree to again

        public const string Text =
@"THIS IS A FAN-MADE APP
AC Server Host is not made, approved or supported by Kunos Simulazioni, the makers of Content Manager or Custom Shaders Patch, or Tailscale. Their names belong to them. You still have to follow the terms of the game, Steam and any other program you use with it.

MODS AND COPYRIGHT
- Only install and share mods you're allowed to. Many mod makers don't let others pass on their work, and paid mods are usually only for the person who bought them.
- Don't share cars or tracks that came with the game or its DLC. Everyone needs their own copy of the game.
- Sharing someone's work without permission can break copyright law. The Pack button and the download ticks only do the sending. Whether you may share a mod is up to you to check.
- Only install mods from people you trust. The app leaves out program files, but no check catches everything.

YOUR SERVER
- You decide who joins your server, and you're responsible for how you run it.
- Anyone with your join link and access to your network can try to join. Use a password, and only send Tailscale invites to people you trust.
- Mods you tick under Let friends download can be downloaded from your PC by people who can reach your server, while it runs.
- With your OK, the app adds Windows Firewall rules for the game's ports and for those downloads. If you turn on router ports, it also opens them on your router while the server runs.
- No cheating, harassment, hate, threats or anything illegal. The host can kick or ban players.

VOICE CHAT
- While your game is on a server, the app opens your microphone. Your voice only leaves your PC while you hold the talk button, or in open mic mode, when you make a sound. You can turn voice chat off in Settings.
- Voices go through the host's PC to players near you. The app doesn't record or save them, but it can't stop someone else from recording. Don't record or stream people without their OK. In many places that's against the law.
- The app itself doesn't encrypt voices. Tailscale does encrypt what goes through it.
- To show who is talking, the app adds a small in-game app to your game folder (apps\lua\ACServerHost). Turning the overlay off in Settings removes it. Players with voice chat on the same server get each other's name and Steam ID, for the names and pictures.
- Don't share private information, and be decent. Hosts can kick or ban, and you can mute anyone.

IT'S ONLY A GAME
Street racing and drifting on public roads is dangerous and illegal. Keep it in the game.

YOUR INFORMATION
- The app has no account and sends nothing to its maker.
- Your settings, passwords, friends' servers, and the names and Steam IDs of people you ban are saved only on this PC.
- Join links go through the acstuff.club website when opened in a browser. If Tailscale is off, the app asks api.ipify.org for your public internet address when you start a server.
- While you host, friends' apps can see your app's version and copy the app from your PC to update themselves. The app only accepts updates signed by its maker.
- People who join your server can see your address, and you can see theirs.

NO PROMISES
The app is free and comes as it is, without any warranty. As far as the law allows, its maker isn't responsible for lost files, bans, damage or other problems from using it. Keep backups of mods you care about.

AGE
If you're under 18, or not an adult where you live, read this with a parent or guardian and get their OK first.

By pressing I agree, you say that you've read this, that you understand it, and that you'll follow it and the laws where you live. If you don't agree, don't use the app.";
    }

    public partial class HostWindow
    {
        bool Agreed { get { return set.TermsAgreed >= Terms.Edition; } }

        void WireTerms()
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            Get<TextBlock>("VersionText").Text = "v" + v.Major + "." + v.Minor + (v.Build > 0 ? "." + v.Build : "");
            Get<TextBlock>("TermsText").Text = Terms.Text;
            var tick = Get<CheckBox>("TermsTick");
            tick.Click += (o, e) => El("TermsYes").IsEnabled = tick.IsChecked == true;
            if (!Agreed) ShowTerms();
        }

        // Before agreeing: agree or quit. Afterwards the same page is only for reading.
        void ShowTerms()
        {
            Get<CheckBox>("TermsTick").IsChecked = false;
            El("TermsYes").IsEnabled = false;
            Show("TermsTick", !Agreed);
            Show("TermsYes", !Agreed);
            Show("TermsQuit", !Agreed);
            Show("TermsClose", Agreed);
            Get<ScrollViewer>("TermsScroll").ScrollToTop();
            Show("TermsBox", true);
        }

        void AgreeToTerms()
        {
            if (Get<CheckBox>("TermsTick").IsChecked != true) return;
            set.TermsAgreed = Terms.Edition;
            set.TermsAgreedOn = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            Save();
            Show("TermsBox", false);
            SetGameApp();
            Say("Welcome! Pick a setup to host, or join a friend.", Plain);
        }
    }
}
