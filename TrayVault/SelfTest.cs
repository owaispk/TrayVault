using System.Text;

namespace TrayVault;

/// <summary>Non-UI checks run with:  TrayVault.exe --selftest &lt;folder&gt;  (writes selftest.txt there)</summary>
static class SelfTest
{
    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        int failures = 0;
        void Check(string name, bool ok) { log.AppendLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failures++; }

        try
        {
            string path = Path.Combine(dir, "vault.dat");
            foreach (var f in new[] { path, path + ".bak", path + ".tmp" }) if (File.Exists(f)) File.Delete(f);

            const string master = "correct horse battery staple";
            const string secret = "S3cret-Pa55-xyzzy";

            var v = new Vault(path);
            v.Create(master);
            v.Entries.Add(new Entry { Name = "Office mail", Category = "Work", Username = "me@work", Password = secret, Favorite = true, Pin = "4821", Notes = "desk 12" });
            v.Save();
            Check("vault file created", File.Exists(path));
            Check("backup kept on save", File.Exists(path + ".bak"));

            byte[] raw = File.ReadAllBytes(path);
            Check("password not in file as UTF-8", !Contains(raw, Encoding.UTF8.GetBytes(secret)));
            Check("password not in file as UTF-16", !Contains(raw, Encoding.Unicode.GetBytes(secret)));
            Check("entry name not in file", !Contains(raw, Encoding.UTF8.GetBytes("Office mail")));

            var v2 = new Vault(path);
            Check("wrong master rejected", !v2.TryUnlock("wrong password!!"));
            Check("still locked after wrong master", !v2.IsUnlocked);
            Check("right master accepted", v2.TryUnlock(master));
            Check("entry round-trips", v2.Entries.Count == 1 && v2.Entries[0].Password == secret
                                       && v2.Entries[0].Category == "Work" && v2.Entries[0].Username == "me@work");
            Check("favorite flag round-trips", v2.Entries[0].Favorite);
            Check("PIN and notes round-trip", v2.Entries[0].Pin == "4821" && v2.Entries[0].Notes == "desk 12");

            v2.ChangeMaster("a brand new master passphrase");
            var v3 = new Vault(path);
            Check("old master rejected after change", !v3.TryUnlock(master));
            Check("new master accepted after change", v3.TryUnlock("a brand new master passphrase"));
            Check("VerifyMaster", v3.VerifyMaster("a brand new master passphrase") && !v3.VerifyMaster(master));

            v3.Lock();
            Check("lock clears entries", !v3.IsUnlocked && v3.Entries.Count == 0);

            // Tamper detection: flip one byte inside the DPAPI layer -> must throw, not silently succeed
            raw = File.ReadAllBytes(path);
            raw[raw.Length / 2] ^= 0xFF;
            File.WriteAllBytes(path + ".tampered", raw);
            bool tamperDetected;
            try { tamperDetected = !new Vault(path + ".tampered").TryUnlock("a brand new master passphrase"); }
            catch (InvalidDataException) { tamperDetected = true; }
            Check("tampered file rejected", tamperDetected);
            File.Delete(path + ".tampered");

            var (simple, skipped1) = Importer.Parse([
                "# comment", "Gmail,me@gmail.com,pa,ss,word", "Bank,,1234,Personal", "broken line", ""]);
            Check("import simple format", simple.Count == 2 && simple[0].Password == "pa" && skipped1 == 1);

            var (browser, _) = Importer.Parse([
                "name,url,username,password,note", "\"Site, Inc\",https://x,bob,\"p,\"\"w\",n"]);
            Check("import browser CSV", browser.Count == 1 && browser[0].Name == "Site, Inc"
                                        && browser[0].Username == "bob" && browser[0].Password == "p,\"w" && browser[0].Notes == "n");
            var (withPin, _) = Importer.Parse(["Office PC,me,pw,Remote Desktop,1234"]);
            Check("import PIN column", withPin.Count == 1 && withPin[0].Pin == "1234" && withPin[0].Category == "Remote Desktop");

            var sorted = Categories.Sorted([
                new Entry { Name = "z", Category = "Zeta custom" }, new Entry { Name = "b", Category = "Email" },
                new Entry { Name = "a", Category = "Email" }, new Entry { Name = "pc", Category = "Remote Desktop" }]).Select(e => e.Name).ToList();
            Check("category ordering", sorted.SequenceEqual(["pc", "a", "b", "z"]));
            var all = Categories.All([new Entry { Category = "Zeta custom" }, new Entry { Category = "email" }]);
            Check("category list = presets + custom", all[0] == "Remote Desktop" && all.Last() == "Zeta custom"
                                                     && all.Count == Categories.Presets.Length + 1);
            Check("default category", new Entry().Category == "Other");

            Check("generator", PasswordGenerator.Generate().Length == 20 && PasswordGenerator.Generate() != PasswordGenerator.Generate());
        }
        catch (Exception ex)
        {
            log.AppendLine("FAIL exception: " + ex);
            failures++;
        }

        log.AppendLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILURE(S)");
        File.WriteAllText(Path.Combine(dir, "selftest.txt"), log.ToString());
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Renders the picker and manage windows with sample (fake) data to PNGs, for visual checks.</summary>
    public static void Screens(string dir)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "screens-vault.dat");
        foreach (var f in new[] { path, path + ".bak" }) if (File.Exists(f)) File.Delete(f);
        var v = new Vault(path);
        v.Create("sample master passphrase");
        v.Entries.AddRange([
            new Entry { Name = "Office PC", Category = "Remote Desktop", Username = @"CORP\owner", Favorite = true, Notes = "Connect via VPN first. Host: office-pc-12" },
            new Entry { Name = "Build server", Category = "Remote Desktop", Username = "admin" },
            new Entry { Name = "Work mail", Category = "Email", Username = "me@work.example", Favorite = true },
            new Entry { Name = "Gmail", Category = "Email", Username = "me@gmail.example" },
            new Entry { Name = "Salary sheet.xlsx", Category = "Files & Documents" },
            new Entry { Name = "Bank app", Category = "Banking", Username = "12345" },
        ]);
        foreach (var e in v.Entries) e.Password = "x";
        v.Entries[0].Pin = "4821";
        v.Save();

        // Renders the window off-screen into a bitmap (never captures the desktop)
        void Snap(Form f, string file, bool keepPosition = false)
        {
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-32000, -32000);
            f.ShowInTaskbar = false;
            f.Show();
            f.Location = new Point(-32000, -32000);
            for (int i = 0; i < 5; i++) Application.DoEvents();
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
            bmp.Save(Path.Combine(dir, file), System.Drawing.Imaging.ImageFormat.Png);
            f.Close();
            f.Dispose();
        }

        foreach (bool dark in new[] { true, false })
        {
            Theme.Load(dark);
            string suffix = dark ? "dark" : "light";
            Snap(new FlyoutForm(v, 20) { NoAnimation = true, NoAutoClose = true }, $"flyout-{suffix}.png", keepPosition: true);
            Snap(new FlyoutForm(new Vault(path), 20) { NoAnimation = true, NoAutoClose = true }, $"locked-{suffix}.png", keepPosition: true);
            Snap(new FlyoutForm(new Vault(Path.Combine(dir, "does-not-exist.dat")), 20) { NoAnimation = true, NoAutoClose = true }, $"setup-{suffix}.png");
            foreach (var page in new[] { "edit", "add", "reveal-ask", "reveal-shown", "settings", "change", "import", "rename", "toast" })
            {
                var f = new FlyoutForm(v, 20) { NoAnimation = true, NoAutoClose = true };
                f.Shown += (_, _) => f.ShowPageForScreens(page, v.Entries[0]);
                Snap(f, $"{page}-{suffix}.png");
            }
        }
        Theme.Load();
        v.Lock();
    }

    static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;
}
