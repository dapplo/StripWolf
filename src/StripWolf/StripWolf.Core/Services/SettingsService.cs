// StripWolf - an open source comic book reader
// Copyright (C) 2026 Dapplo - Robin Krom
//
// For more information see: https://github.com/dapplo/StripWolf
// The StripWolf project is hosted on GitHub https://github.com/dapplo/StripWolf
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Core.Data;
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// Service for persisting application settings with secure password storage
/// </summary>
public class SettingsService
{
    private const string SettingsFileName = "settings.json";
    private const string PasswordsFileName = "credentials.dat";
    private const string CatalogueKeysFileName = "catalogues.dat";
    
    private readonly string _settingsDir;
    private readonly string _settingsPath;
    private readonly string _passwordsPath;
    private readonly string _catalogueKeysPath;
    private readonly byte[] _encryptionKey;
    private readonly Lock _settingsLock = new();
    private readonly Lock _saveQueueLock = new();
    
    private AppSettings? _cachedSettings;
    private AppSettings? _pendingSaveSnapshot;
    private readonly List<TaskCompletionSource> _pendingSaveCompletions = [];
    private bool _isProcessingSaveQueue;

    public class SensitiveServerData
    {
        public string? Password { get; set; }
        public string? ApiKey { get; set; }
    }

    public event EventHandler<AppSettings>? SettingsChanged;

    public SettingsService() : this(AppPaths.DefaultAppDataDirectory)
    {
    }

    /// <summary>
    /// Use a specific settings directory (used by the tests)
    /// </summary>
    internal SettingsService(string settingsDirectory)
    {
        _settingsDir = settingsDirectory;
        Directory.CreateDirectory(_settingsDir);
        _settingsPath = Path.Combine(_settingsDir, SettingsFileName);
        _passwordsPath = Path.Combine(_settingsDir, PasswordsFileName);
        _catalogueKeysPath = Path.Combine(_settingsDir, CatalogueKeysFileName);
        _encryptionKey = CredentialKeyStore.GetOrCreateKey(Path.Combine(_settingsDir, ".key"));
        CredentialKeyStore.RestrictToCurrentUser(_passwordsPath);
        CredentialKeyStore.RestrictToCurrentUser(_catalogueKeysPath);
    }

    /// <summary>
    /// Load settings from disk
    /// </summary>
    public AppSettings LoadSettings()
    {
        lock (_settingsLock)
        {
            EnsureSettingsLoaded();
            return _cachedSettings!.Clone();
        }
    }

    /// <summary>
    /// Change only the fields the caller owns, on top of the current settings, and save them.
    /// The action runs synchronously under a lock (don't await or call back into this service from it).
    /// </summary>
    public Task UpdateSettingsAsync(Action<AppSettings> updateAction)
    {
        AppSettings snapshot;

        lock (_settingsLock)
        {
            EnsureSettingsLoaded();
            snapshot = _cachedSettings!.Clone();
            updateAction(snapshot);
            NormalizeSectionPreferences(snapshot);
            _cachedSettings = snapshot.Clone();

            // Queue while still holding the lock: queued outside of it, two concurrent updates could be queued in the
            // opposite order, and the older snapshot was written last (the newer change was missing on disk).
            return QueueSettingsSave(snapshot);
        }
    }

    // Note: SaveSettingsAsync(AppSettings) was removed. Saving a whole (stale) snapshot overwrote changes which were made
    // elsewhere in the meantime (trial unlock, viewed comics, folder bookmarks, section layout...).

    /// <summary>
    /// Encrypts and saves passwords to a separate file
    /// </summary>
    private async Task SavePasswordsAsync(AppSettings settings)
    {
        var sensitiveData = new Dictionary<int, SensitiveServerData>();
        foreach (var server in settings.Servers)
        {
            if (!string.IsNullOrEmpty(server.Password) || !string.IsNullOrEmpty(server.ApiKey))
            {
                sensitiveData[server.Id] = new SensitiveServerData { Password = server.Password, ApiKey = server.ApiKey };
            }
        }

        var json = JsonSerializer.Serialize(sensitiveData, StripWolfJsonContext.Default.DictionaryIntSensitiveServerData);
        var encrypted = Encrypt(json);
        await CredentialKeyStore.WritePrivateFileAsync(_passwordsPath, encrypted);
    }

    /// <summary>
    /// Encrypts and saves the user's keys for the online catalogues; without any key there is no file
    /// </summary>
    private async Task SaveCatalogueKeysAsync(CatalogueKeys keys)
    {
        if (keys.IsEmpty)
        {
            File.Delete(_catalogueKeysPath);
            return;
        }
        await CredentialKeyStore.WritePrivateFileAsync(_catalogueKeysPath, Encrypt(JsonSerializer.Serialize(keys, StripWolfJsonContext.Default.CatalogueKeys)));
    }

    private void LoadCatalogueKeys(AppSettings settings)
    {
        if (!File.Exists(_catalogueKeysPath))
        {
            return;
        }
        try
        {
            settings.CatalogueKeys = JsonSerializer.Deserialize(Decrypt(File.ReadAllBytes(_catalogueKeysPath)), StripWolfJsonContext.Default.CatalogueKeys) ?? settings.CatalogueKeys;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            // a damaged file or another encryption key must not prevent the settings from loading: the keys need to be entered again
            Logger.Warning($"The keys of the online catalogues can't be read: {ex.Message}");
        }
    }

    /// <summary>
    /// An encrypted file of its own in the settings folder, for a part of the app that keeps a key; null when it is not there or
    /// can't be read (damaged, another encryption key)
    /// </summary>
    internal string? LoadPrivateFile(string name)
    {
        var path = Path.Combine(_settingsDir, name);
        try
        {
            return File.Exists(path) ? Decrypt(File.ReadAllBytes(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Logger.Warning($"{name} can't be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>Writes the file <see cref="LoadPrivateFile"/> reads, or deletes it when <paramref name="content"/> is null</summary>
    internal void SavePrivateFile(string name, string? content)
    {
        var path = Path.Combine(_settingsDir, name);
        if (content is null)
        {
            File.Delete(path);
            return;
        }
        CredentialKeyStore.WritePrivateFile(path, Encrypt(content));
    }

    /// <summary>
    /// Write to a temporary file and move it over the target, so a crash or power loss while writing
    /// can never leave a truncated settings file behind (File.WriteAll* truncates first). credentials.dat is written with CredentialKeyStore.WritePrivateFileAsync.
    /// </summary>
    private static async Task WriteFileAtomicallyAsync(string path, byte[] content)
    {
        var tempPath = path + ".tmp";
        await File.WriteAllBytesAsync(tempPath, content);
        File.Move(tempPath, path, overwrite: true);
    }

    /// <summary>
    /// Loads and decrypts sensitive data from the separate file
    /// </summary>
    private void LoadPasswords(AppSettings settings)
    {
        if (!File.Exists(_passwordsPath))
        {
            return;
        }

        try
        {
            var encrypted = File.ReadAllBytes(_passwordsPath);
            var json = Decrypt(encrypted);
            
            // Try new format first (SensitiveServerData)
            try 
            {
                var sensitiveData = JsonSerializer.Deserialize(json, StripWolfJsonContext.Default.DictionaryIntSensitiveServerData);
                if (sensitiveData is not null)
                {
                    foreach (var server in settings.Servers)
                    {
                        if (sensitiveData.TryGetValue(server.Id, out var data))
                        {
                            server.Password = data.Password ?? string.Empty;
                            server.ApiKey = data.ApiKey ?? string.Empty;
                        }
                    }
                    return;
                }
            }
            catch { /* fallback to old format */ }

            // Fallback to old format (string password only)
            var passwords = JsonSerializer.Deserialize(json, StripWolfJsonContext.Default.DictionaryIntString);
            if (passwords is not null)
            {
                foreach (var server in settings.Servers)
                {
                    if (passwords.TryGetValue(server.Id, out var password))
                    {
                        server.Password = password;
                    }
                }
            }
        }
        catch (IOException)
        {
            // If passwords file cannot be read, passwords will need to be re-entered
        }
        catch (JsonException)
        {
            // If passwords file is corrupted, passwords will need to be re-entered
        }
        catch (CryptographicException)
        {
            // If decryption fails (key changed), passwords will need to be re-entered
        }
        catch (Exception ex)
        {
            // Anything else (e.g. a truncated file) must not prevent the settings from loading
            System.Diagnostics.Debug.WriteLine($"SettingsService: Failed to load credentials: {ex.Message}");
        }
    }

    /// <summary>
    /// Encrypt a string using AES-GCM
    /// </summary>
    private byte[] Encrypt(string plainText)
    {
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        var cipherBytes = new byte[plainBytes.Length];

        using var aes = new AesGcm(_encryptionKey, AesGcm.TagByteSizes.MaxSize);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        // Combine nonce + tag + cipher for storage
        var result = new byte[nonce.Length + tag.Length + cipherBytes.Length];
        Buffer.BlockCopy(nonce, 0, result, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, result, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipherBytes, 0, result, nonce.Length + tag.Length, cipherBytes.Length);

        return result;
    }

    /// <summary>
    /// Decrypt a byte array using AES-GCM
    /// </summary>
    private string Decrypt(byte[] encrypted)
    {
        var nonceSize = AesGcm.NonceByteSizes.MaxSize;
        var tagSize = AesGcm.TagByteSizes.MaxSize;

        if (encrypted.Length < nonceSize + tagSize)
        {
            throw new CryptographicException("Encrypted data is too short");
        }

        var nonce = new byte[nonceSize];
        var tag = new byte[tagSize];
        var cipherBytes = new byte[encrypted.Length - nonceSize - tagSize];

        Buffer.BlockCopy(encrypted, 0, nonce, 0, nonceSize);
        Buffer.BlockCopy(encrypted, nonceSize, tag, 0, tagSize);
        Buffer.BlockCopy(encrypted, nonceSize + tagSize, cipherBytes, 0, cipherBytes.Length);

        var plainBytes = new byte[cipherBytes.Length];
        using var aes = new AesGcm(_encryptionKey, tagSize);
        aes.Decrypt(nonce, cipherBytes, tag, plainBytes);

        return Encoding.UTF8.GetString(plainBytes);
    }

    private static void NormalizeSectionPreferences(AppSettings settings)
    {
        settings.LibrarySections = SectionLayoutSettings.MergeWithDefaults(
            settings.LibrarySections,
            SectionLayoutSettings.CreateDefaultLibrarySections());

        settings.KomgaSections = SectionLayoutSettings.MergeWithDefaults(
            settings.KomgaSections,
            SectionLayoutSettings.CreateDefaultKomgaSections());
    }

    private void EnsureSettingsLoaded()
    {
        if (_cachedSettings is not null)
        {
            return;
        }

        var loadedSettings = new AppSettings();

        if (File.Exists(_settingsPath))
        {
            try
            {
                var json = File.ReadAllText(_settingsPath);
                loadedSettings = JsonSerializer.Deserialize(json, StripWolfJsonContext.Default.AppSettings) ?? new AppSettings();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                loadedSettings = new AppSettings();
            }
            catch (JsonException ex)
            {
                // The next save overwrites the file with the defaults (servers, trial state and bookmarks gone):
                // keep the broken file, so it can be repaired by hand
                Logger.Error("The settings file can't be read, starting with the default settings", ex);
                try
                {
                    File.Copy(_settingsPath, _settingsPath + ".corrupt", overwrite: true);
                }
                catch (Exception copyException) when (copyException is IOException or UnauthorizedAccessException)
                {
                    // Nothing more we can do
                }
                loadedSettings = new AppSettings();
            }
        }

        NormalizeSectionPreferences(loadedSettings);
        LoadPasswords(loadedSettings);
        LoadCatalogueKeys(loadedSettings);
        _cachedSettings = loadedSettings;
    }

    private Task QueueSettingsSave(AppSettings snapshot)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_saveQueueLock)
        {
            _pendingSaveSnapshot = snapshot.Clone();
            _pendingSaveCompletions.Add(completion);

            if (_isProcessingSaveQueue)
            {
                return completion.Task;
            }

            _isProcessingSaveQueue = true;
        }

        // Write on the thread pool: QueueSettingsSave is called while holding the settings lock
        _ = Task.Run(ProcessSaveQueueAsync);
        return completion.Task;
    }

    private async Task ProcessSaveQueueAsync()
    {
        while (true)
        {
            AppSettings snapshot;
            List<TaskCompletionSource> completions;

            lock (_saveQueueLock)
            {
                if (_pendingSaveSnapshot is null)
                {
                    _isProcessingSaveQueue = false;
                    return;
                }

                snapshot = _pendingSaveSnapshot;
                _pendingSaveSnapshot = null;
                completions = [.. _pendingSaveCompletions];
                _pendingSaveCompletions.Clear();
            }

            try
            {
                await PersistSettingsSnapshotAsync(snapshot);
                SettingsChanged?.Invoke(this, snapshot.Clone());
                foreach (var completion in completions)
                {
                    completion.TrySetResult();
                }
            }
            catch (Exception ex)
            {
                foreach (var completion in completions)
                {
                    completion.TrySetException(ex);
                }
            }
        }
    }

    private async Task PersistSettingsSnapshotAsync(AppSettings snapshot)
    {
        var settingsToSave = snapshot.Clone();
        foreach (var server in settingsToSave.Servers)
        {
            server.Password = string.Empty;
            server.ApiKey = string.Empty;
        }

        var json = JsonSerializer.Serialize(settingsToSave, StripWolfJsonContext.Default.AppSettings);
        await WriteFileAtomicallyAsync(_settingsPath, Encoding.UTF8.GetBytes(json));
        await SavePasswordsAsync(snapshot);
        await SaveCatalogueKeysAsync(snapshot.CatalogueKeys);
    }
}
