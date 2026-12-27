using System.Diagnostics;
using System.IO.Compression;

namespace HospitalManagementSystem.Data;

/// <summary>Offline network backup. GnuPG prompts locally, keeping secrets out of program arguments.</summary>
internal static class Backups
{
    internal static void Run(string database, string archive, bool restore)
    {
        database = Path.GetFullPath(database);
        archive = Path.GetFullPath(archive);
        string temp = Directory.CreateTempSubdirectory("hms-backup-").FullName;
        try
        {
            string zip = Path.Combine(temp, "snapshot.zip");
            string files = Directory.CreateDirectory(Path.Combine(temp, "files")).FullName;
            if (restore)
            {
                Crypt(archive, zip, true);
                ZipFile.ExtractToDirectory(zip, files);
                var root = Path.Combine(files, "hospital.db");
                var sources = Network(root);
                foreach (string file in sources)
                {
                    Check(file);
                    string dest = database + file[root.Length..];
                    if (File.Exists(dest) || File.Exists(dest + "-wal") || File.Exists(dest + "-shm"))
                        throw new IOException("Restore requires a new database path.");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(database)!);
                foreach (string file in sources.AsEnumerable().Reverse()) File.Copy(file, database + file[root.Length..], false);
            }
            else
            {
                foreach (string path in Network(database))
                {
                    var copy = Path.Combine(files, "hospital.db" + path[database.Length..]);
                    if (!File.Exists(path)) throw new FileNotFoundException("Missing branch database.");
                    new SqliteDb(path).ExecuteNonQuery("VACUUM INTO ?", copy);
                    Check(copy);
                }
                ZipFile.CreateFromDirectory(files, zip);
                Crypt(zip, archive, false);
            }
        }
        finally { Directory.Delete(temp, true); }
    }

    private static List<string> Network(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Hospital database missing.");
        List<string> files = [path];
        var db = new SqliteDb(path);
        if (db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE name='branches'") > 0)
            foreach (var key in db.Query("SELECT file_key FROM branches", r => r.GetString(0)))
            {
                if (!Guid.TryParseExact(key, "N", out _)) throw new InvalidDataException("Invalid branch identifier.");
                files.Add(path + "." + key + ".db");
            }
        return files;
    }

    private static void Check(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Missing backup data.");
        var db = new SqliteDb(path);
        if (db.ExecuteScalar<string>("PRAGMA integrity_check") != "ok" || db.ExecuteScalar<string>("PRAGMA foreign_key_check") != null ||
           db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('users','patients','billing')") != 3)
            throw new InvalidDataException("Snapshot failed validation.");
    }

    private static void Crypt(string input, string output, bool restore)
    {
        if (File.Exists(output)) throw new IOException("Choose a new output file.");
        var options = new ProcessStartInfo("gpg") { UseShellExecute = false };
        foreach (string argument in new[] { "--no-symkey-cache", "--output", output, restore ? "--decrypt" : "--symmetric", input })
            options.ArgumentList.Add(argument);
        using var process = Process.Start(options) ?? throw new IOException("Cannot start GnuPG.");
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException("GnuPG operation failed.");
    }
}
