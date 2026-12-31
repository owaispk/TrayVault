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
            foreach (var f in new[] { path, path + ".bak", path + ".tmp", Path.Combine(dir, "vault.hello") }) if (File.Exists(f)) File.Delete(f);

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

            // Windows Hello wrapping, with a stand-in signer (the real one needs a fingerprint/face and the TPM)
            Func<byte[], bool, Task<byte[]>> Signer(string secretKey) =>
                (challenge, _) => Task.FromResult(System.Security.Cryptography.HMACSHA256.HashData(Encoding.UTF8.GetBytes(secretKey), challenge));
            Vault Probe(string signerKey) => new(path) { HelloSigner = Signer(signerKey), HelloDeleter = () => { } };
            v3.HelloSigner = Signer("tpm-key-1");
            v3.HelloDeleter = () => { };
            v3.EnableHelloAsync().GetAwaiter().GetResult();
            Check("hello: enable writes file", v3.HelloEnabled && File.Exists(Path.Combine(dir, "vault.hello")));
            var h1 = Probe("tpm-key-1");
            h1.UnlockWithHelloAsync().GetAwaiter().GetResult();
            Check("hello: unlock opens vault", h1.IsUnlocked && h1.Entries.Count == 1 && h1.Entries[0].Password == secret);
            h1.Save();   // saving keeps the same key, so Hello keeps working
            var h1b = Probe("tpm-key-1");
            h1b.UnlockWithHelloAsync().GetAwaiter().GetResult();
            Check("hello: still works after save", h1b.IsUnlocked);
            bool rejected = false;
            try { Probe("some-other-key").UnlockWithHelloAsync().GetAwaiter().GetResult(); }
            catch (HelloException ex) { rejected = ex.Problem == HelloProblem.Reset; }
            Check("hello: other key rejected and turned off", rejected && !v3.HelloEnabled);
            v3.EnableHelloAsync().GetAwaiter().GetResult();
            v3.ChangeMaster("another new master passphrase");
            rejected = false;
            try { Probe("tpm-key-1").UnlockWithHelloAsync().GetAwaiter().GetResult(); }
            catch (HelloException ex) { rejected = ex.Problem == HelloProblem.Reset; }
            Check("hello: stale after master change", rejected && !v3.HelloEnabled);
            v3.EnableHelloAsync().GetAwaiter().GetResult();
            var h2 = Probe("tpm-key-1");
            h2.UnlockWithHelloAsync().GetAwaiter().GetResult();
            Check("hello: re-enabled after master change", h2.IsUnlocked);
            byte[] helloRaw = File.ReadAllBytes(v3.HelloPath);
            Check("hello: file is DPAPI-wrapped", !Contains(helloRaw, "TVHL1"u8.ToArray()));
            v3.DisableHello();
            Check("hello: disable removes file", !v3.HelloEnabled);
            h1.Lock(); h1b.Lock(); h2.Lock();
            Check("VerifyMaster after change", v3.VerifyMaster("another new master passphrase"));

            // Backups: portable (no DPAPI), master-password protected, restorable
            string bdir = Path.Combine(dir, "backups");
            if (Directory.Exists(bdir)) Directory.Delete(bdir, true);
            string bpath = v3.WriteBackup(bdir);
            byte[] braw = File.ReadAllBytes(bpath);
            Check("backup: file written", File.Exists(bpath) && bpath.EndsWith(Vault.BackupExtension));
            Check("backup: password not in file", !Contains(braw, Encoding.UTF8.GetBytes(secret)) && !Contains(braw, Encoding.Unicode.GetBytes(secret)));
            Check("backup: no DPAPI layer (portable)", braw.AsSpan(0, 5).SequenceEqual("TVBK1"u8));
            Check("backup: second backup gets its own name", v3.WriteBackup(bdir) != bpath);
            Check("backup: wrong password rejected", Vault.OpenBackup(bpath, "wrong password!!") == null);
            var opened = Vault.OpenBackup(bpath, "another new master passphrase");
            Check("backup: opens with master", opened != null && opened.Entries.Count == 1 && opened.Entries[0].Password == secret);
            bool notBackup = false;
            try { Vault.OpenBackup(path, "x"); } catch (InvalidDataException) { notBackup = true; }
            Check("backup: vault file is not accepted as backup", notBackup);
            string newPc = Path.Combine(dir, "newpc", "vault.dat");
            if (Directory.Exists(Path.GetDirectoryName(newPc))) Directory.Delete(Path.GetDirectoryName(newPc)!, true);
            var fresh = new Vault(newPc);
            Check("restore: new PC vault from backup", fresh.CreateFromBackup(opened!, "another new master passphrase")
                                                    && fresh.Entries.Count == 1 && fresh.Entries[0].Pin == "4821");
            Check("restore: new vault reopens", new Vault(newPc).TryUnlock("another new master passphrase"));
            fresh.Lock();
            v3.Entries.Clear();
            v3.Entries.Add(new Entry { Name = "temp" });
            v3.Save();
            v3.RestoreEntries(opened!);
            var v4 = new Vault(path);
            Check("restore: replaces entries, keeps master", v4.TryUnlock("another new master passphrase")
                                                          && v4.Entries.Count == 1 && v4.Entries[0].Name == "Office mail");
            Check("restore: keeps copy of previous vault", File.Exists(Path.Combine(dir, "vault.before-restore.dat")));
            v4.Lock();
            Check("cloud folder detected", BackupPlaces.CloudName(@"C:\Users\me\OneDrive - Contoso\x") == "OneDrive"
                                           && BackupPlaces.CloudName(@"E:\TrayVault Backups") == null);

            v3.Lock();
            Check("lock clears entries", !v3.IsUnlocked && v3.Entries.Count == 0);

            // Tamper detection: flip one byte inside the DPAPI layer -> must throw, not silently succeed
            raw = File.ReadAllBytes(path);
            raw[raw.Length / 2] ^= 0xFF;
            File.WriteAllBytes(path + ".tampered", raw);
            bool tamperDetected;
            try { tamperDetected = !new Vault(path + ".tampered").TryUnlock("another new master passphrase"); }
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
        foreach (var f in new[] { path, path + ".bak", Path.ChangeExtension(path, ".hello") }) if (File.Exists(f)) File.Delete(f);
        var v = new Vault(path) { HelloDeleter = () => { } };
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
            v.HelloSigner = (c, _) => Task.FromResult(c);
            v.EnableHelloAsync().GetAwaiter().GetResult();
            Snap(new FlyoutForm(new Vault(path) { HelloDeleter = () => { } }, 20) { NoAnimation = true, NoAutoClose = true }, $"locked-hello-{suffix}.png");
            v.DisableHello();
            Snap(new FlyoutForm(new Vault(Path.Combine(dir, "does-not-exist.dat")), 20) { NoAnimation = true, NoAutoClose = true }, $"setup-{suffix}.png");
            foreach (var page in new[] { "edit", "add", "reveal-ask", "reveal-shown", "settings", "change", "import", "rename", "hello", "backup", "restore", "toast" })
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
