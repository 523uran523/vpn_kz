using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace KzVpn
{
    // Registration through the owner's kzvk-enroll service. One key registers one
    // device; the response is stored locally and never written to logs.
    internal static class EnrollClient
    {
        internal const string Base = "https://kzvk.212-19-134-251.sslip.io:8443";
        internal const string Site = Base + "/";
        internal const string Host = "kzvk.212-19-134-251.sslip.io";
        private const string Join = "https://vk.ru/call/join/";
        // Activating a key restarts server units, so the answer can take tens of
        // seconds. The old 12 s request timeout aborted the call after the server
        // had already spent the key, and the client reported it as "no connection".
        private const int ConnectTimeout = 60000, ReadTimeout = 90000, AnswerLimit = 1048576;

        internal sealed class Failure : Exception
        {
            internal readonly string Code;
            internal Failure(string code) : base(code) { Code = code; }
        }
        internal sealed class Enrolled
        {
            internal string KzProfile, VkProfile, Address;
        }
        static EnrollClient()
        {
            // The service only speaks modern TLS; the 4.0 process default is older.
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
        }
        internal static Enrolled Activate(string key, string callUrl, string deviceKey, string deviceName)
        {
            string link = NormalizeCallUrl(callUrl);
            if (!ValidKey(key) || !ValidCallUrl(link)) throw new Failure("invalid_request");
            if (String.IsNullOrWhiteSpace(deviceKey) || deviceKey.Length > 128) throw new Failure("invalid_device_key");
            string body;
            try
            {
                body = new JavaScriptSerializer { MaxJsonLength = 8192 }.Serialize(new Dictionary<string, object> {
                    { "key", key.Trim().ToUpperInvariant() }, { "vk_call_url", link },
                    { "device_public_key", deviceKey }, { "device_name", String.IsNullOrWhiteSpace(deviceName) ? "windows" : deviceName } });
            }
            catch { throw new Failure("invalid_request"); }
            return Activate(key, link, deviceKey, deviceName, body);
        }
        // The server may restart units after activating a key, so the first
        // request can succeed while the answer is lost (connection reset).
        // We retry once; a "key already used" on the second attempt means the
        // key was spent and the answer was lost — this is reported separately.
        private static Enrolled ActivateOnce(string key, string callUrl, string deviceKey, string deviceName, string body)
        {
            string answer = Post("/api/activate", body, ReadTimeout);
            Dictionary<string, object> parsed;
            try { parsed = new JavaScriptSerializer { MaxJsonLength = AnswerLimit, RecursionLimit = 8 }.Deserialize<Dictionary<string, object>>(answer); }
            catch { throw new Failure("invalid_answer"); }
            if (parsed == null) throw new Failure("invalid_answer");
            var kz = parsed.ContainsKey("kz_profile") ? parsed["kz_profile"] as Dictionary<string, object> : null;
            var vk = parsed.ContainsKey("vk_profile") ? parsed["vk_profile"] as Dictionary<string, object> : null;
            if (kz == null || vk == null) throw new Failure("invalid_answer");
            var serializer = new JavaScriptSerializer { MaxJsonLength = AnswerLimit };
            return new Enrolled
            {
                KzProfile = serializer.Serialize(kz),
                VkProfile = serializer.Serialize(vk),
                Address = parsed.ContainsKey("address") && parsed["address"] is string ? (string)parsed["address"] : ""
            };
        }
        private static Enrolled Activate(string key, string callUrl, string deviceKey, string deviceName, string body)
        {
            try { return ActivateOnce(key, callUrl, deviceKey, deviceName, body); }
            catch (Failure error)
            {
                if (error.Code == "network_error")
                {
                    // The server may have already spent the key; retry once.
                    try { return ActivateOnce(key, callUrl, deviceKey, deviceName, body); }
                    catch (Failure second)
                    {
                        // First request went through (key spent), second says key is
                        // already used — the original answer was lost in the wire.
                        if (second.Code == "key_already_used")
                            throw new Failure("answer_lost");
                        throw;
                    }
                }
                throw;
            }
        }
        private static string Post(string path, string body, int readTimeout)
        {
            HttpWebRequest request = null;
            try
            {
                request = (HttpWebRequest)WebRequest.Create(Base + path);
                request.Method = "POST";
                request.Timeout = ConnectTimeout;
                request.ReadWriteTimeout = readTimeout;
                request.ContentType = "application/json; charset=utf-8";
                request.UserAgent = "KZ-VPN-Windows";
                request.AllowAutoRedirect = false;
                byte[] data = Encoding.UTF8.GetBytes(body);
                request.ContentLength = data.Length;
                using (Stream stream = request.GetRequestStream()) stream.Write(data, 0, data.Length);
                using (var response = (HttpWebResponse)request.GetResponse()) return Read(response);
            }
            catch (WebException failure)
            {
                var response = failure.Response as HttpWebResponse;
                if (response == null) throw new Failure("network_error");
                using (response)
                {
                    string code;
                    try { code = ErrorCode(Read(response)); }
                    catch (Failure inner) { code = inner.Code; }
                    throw new Failure(String.IsNullOrEmpty(code) ? "network_error" : code);
                }
            }
            catch (Failure) { throw; }
            catch { throw new Failure("network_error"); }
        }
        private static string Read(HttpWebResponse response)
        {
            int status = (int)response.StatusCode;
            string text;
            using (Stream stream = response.GetResponseStream()) text = stream == null ? "" : ReadAll(stream);
            if (status < 400) return text;
            throw new Failure(ErrorCode(text));
        }
        private static string ErrorCode(string text)
        {
            try
            {
                var parsed = new JavaScriptSerializer { MaxJsonLength = AnswerLimit }.Deserialize<Dictionary<string, object>>(text);
                if (parsed != null && parsed.ContainsKey("error") && parsed["error"] != null)
                {
                    string code = Convert.ToString(parsed["error"], CultureInfo.InvariantCulture);
                    if (!String.IsNullOrWhiteSpace(code) && code.Length <= 64) return code;
                }
            }
            catch { }
            return "server_error";
        }
        private static string ReadAll(Stream input)
        {
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[8192]; int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    memory.Write(buffer, 0, read);
                    if (memory.Length > AnswerLimit) throw new Failure("invalid_answer");
                }
                return Encoding.UTF8.GetString(memory.ToArray());
            }
        }
        private static readonly string[] JoinHosts = { "https://vk.ru/call/join/", "https://vk.com/call/join/", "https://m.vk.com/call/join/", "https://vk.me/call/join/" };
        internal static string NormalizeCallUrl(string value)
        {
            string text = (value ?? "").Trim();
            foreach (string host in JoinHosts)
                if (text.StartsWith(host, StringComparison.OrdinalIgnoreCase)) return Join + text.Substring(host.Length);
            // VK copies only the call identifier in some places. An identifier on
            // its own is completed to the canonical link instead of being rejected,
            // because that is exactly what the owner sees in the app.
            if (text.IndexOf("://", StringComparison.Ordinal) < 0 && text.IndexOf('/') < 0 && BareCallId(text)) return Join + text;
            return text;
        }
        private static bool BareCallId(string value)
        {
            if (value.Length < 10 || value.Length > 256) return false;
            foreach (char symbol in value)
                if (!(symbol >= 'A' && symbol <= 'Z' || symbol >= 'a' && symbol <= 'z' || symbol >= '0' && symbol <= '9' || symbol == '_' || symbol == '-')) return false;
            return true;
        }
        internal static bool ValidCallUrl(string value)
        {
            string text = NormalizeCallUrl(value);
            if (!text.StartsWith(Join, StringComparison.Ordinal)) return false;
            string id = text.Substring(Join.Length);
            if (id.Length < 10 || id.Length > 256) return false;
            foreach (char symbol in id)
                if (!(symbol >= 'A' && symbol <= 'Z' || symbol >= 'a' && symbol <= 'z' || symbol >= '0' && symbol <= '9' || symbol == '_' || symbol == '-')) return false;
            return true;
        }
        internal static bool ValidKey(string value)
        {
            string text = (value ?? "").Trim();
            if (text.Length != 19 || !text.StartsWith("KZVK-", StringComparison.Ordinal)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (i == 4 || i == 9 || i == 14) { if (text[i] != '-') return false; continue; }
                char symbol = text[i];
                if (!(symbol >= 'A' && symbol <= 'Z' || symbol >= '2' && symbol <= '9')) return false;
            }
            return true;
        }
        internal static string Message(string code)
        {
            switch (code)
            {
                case "unknown_key": return "Ключ не найден. Проверьте ввод.";
                case "key_already_used": return "Этот ключ уже использован. Получите новый на сайте.";
                case "answer_lost": return "Сервер принял ключ, но ответ не дошёл. Устройство зарегистрировано: получите новый ключ на сайте и повторите — адрес и настройки сохранятся.";
                case "key_expired": return "Срок действия ключа истёк. Получите новый на сайте.";
                case "invalid_call_url": return "Ссылка на звонок VK выглядит неверно.";
                case "invalid_device_key": return "Ключ устройства не принят. Перезапустите приложение.";
                case "too_many_devices": return "Достигнут лимит устройств на сервере.";
                case "too_many_attempts": return "Слишком много попыток. Подождите 5 минут.";
                case "address_pool_exhausted": return "На сервере закончились свободные адреса.";
                case "candidate_check_failed": return "Сервер отклонил новую конфигурацию.";
                case "kz_restart_failed": case "kz_not_active": case "kz_users_lost": return "Не удалось обновить KZ-сервер.";
                case "vk_backend_restart_failed": case "vk_backend_not_active": case "vk_peers_lost": return "Не удалось обновить VK-сервер.";
                case "unexpected_kz_inbound": case "unexpected_kz_users": case "unexpected_vk_endpoint": case "unexpected_vk_peers": return "Конфигурация сервера неожиданно изменилась.";
                case "invalid_answer": return "Сервер вернул неполный ответ.";
                case "invalid_kz_profile": return "Сервер вернул неожиданный обычный профиль. Профили не изменены.";
                case "invalid_vk_profile": return "Сервер вернул неожиданный VK-профиль. Профили не изменены.";
                case "prepare_failed": return "Не удалось подготовить профили. Прежняя настройка не изменена.";
                case "journal_failed": return "Сервер ответил, но защищённый журнал недоступен. Ключ уже использован: нужен новый ключ.";
                case "private_folder": return "Защищённая папка профилей недоступна или принадлежит другой учётной записи. Ключ использован: нужен новый ключ.";
                case "engine_running": return "Обнаружен работающий sing-box. Остановите VPN и повторите.";
                case "engine_missing": return "Проверенный sing-box не найден рядом с приложением.";
                case "helper_missing": return "VK-транспорт не найден рядом с приложением.";
                case "device_key_file": return "Файл ключа устройства повреждён. Удалите device.key в папке KzVpnControl и повторите.";
                case "device_key_local": return "Не удалось создать ключ устройства на этом компьютере.";
                case "profile_save_failed": return "Не удалось сохранить профили локально. Проверьте права к папке KzVpnControl.";
                case "network_error": return "Нет связи с сервером регистрации.";
                case "invalid_request": return "Проверьте ключ и ссылку на звонок.";
                case "forbidden": return "Сервер отклонил запрос.";
                case "server_error": return "Сервер регистрации не ответил.";
                default: return "Регистрация не удалась: " + (String.IsNullOrEmpty(code) ? "server_error" : code);
            }
        }
        internal static string ProfileFolder { get { return Path.Combine(DeviceIdentity.Folder, "profiles"); } }
internal static bool HasProfiles
    {
        get
        {
            return ValidProfileFile(Path.Combine(ProfileFolder, "kz-profile.json"))
                && ValidProfileFile(Path.Combine(ProfileFolder, "vk-profile.json"));
        }
    }

    private static bool ValidProfileFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > AnswerLimit) return false;
            return ValidProfileJson(File.ReadAllText(path, Encoding.UTF8));
        }
        catch { return false; }
    }

    private static bool ValidProfileJson(string text)
    {
        if (String.IsNullOrWhiteSpace(text)) return false;
        try
        {
            var parsed = new JavaScriptSerializer { MaxJsonLength = AnswerLimit, RecursionLimit = 16 }
                .Deserialize<Dictionary<string, object>>(text);
            return parsed != null && parsed.Count > 0;
        }
        catch { return false; }
    }
        // Received profiles are reference copies. They never replace the VPN paths
        // by themselves: the owner still chooses a profile explicitly.
        internal static bool SaveProfiles(Enrolled value)
{
    if (value == null || !ValidProfileJson(value.KzProfile) || !ValidProfileJson(value.VkProfile)) return false;
    string kzTemp = null, vkTemp = null;
    try
    {
        string folder = ProfileFolder;
        Directory.CreateDirectory(folder);
        string kzPath = Path.Combine(folder, "kz-profile.json");
        string vkPath = Path.Combine(folder, "vk-profile.json");
        kzTemp = kzPath + ".tmp";
        vkTemp = vkPath + ".tmp";
        var encoding = new UTF8Encoding(false);
        File.WriteAllText(kzTemp, value.KzProfile, encoding);
        File.WriteAllText(vkTemp, value.VkProfile, encoding);
        File.Copy(kzTemp, kzPath, true);
        File.Copy(vkTemp, vkPath, true);
        return HasProfiles;
    }
    catch
    {
        return false;
    }
    finally
    {
        TryDelete(kzTemp);
        TryDelete(vkTemp);
    }
}

private static void TryDelete(string path)
{
    if (path == null) return;
    try { File.Delete(path); } catch { }
}
        internal static string DownloadsFolder
        {
            get
            {
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (String.IsNullOrWhiteSpace(profile)) return ProfileFolder;
                return Path.Combine(PathRules.Normalize(profile), "Downloads", "VK Tunnel");
            }
        }
        internal static string SaveCopies()
        {
            if (!HasProfiles) return null;
            Directory.CreateDirectory(DownloadsFolder);
            foreach (string name in new[] { "kz-profile.json", "vk-profile.json" })
                File.Copy(Path.Combine(ProfileFolder, name), Path.Combine(DownloadsFolder, name), true);
            return DownloadsFolder;
        }
    }
}
