namespace Amib
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;

    public static class NetClient
    {
        public static readonly object ConsoleLock = new object();
        public static readonly HttpClient SharedHttp;

        private static readonly Regex FormTagRegex = new Regex(
            "<form\\b[^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex InputTagRegex = new Regex(
            "<input\\b[^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex ActionAttrRegex = new Regex(
            "\\baction\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s>]+))",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex NameAttrRegex = new Regex(
            "\\bname\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s>]+))",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex ValueAttrRegex = new Regex(
            "\\bvalue\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s>]+))",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        static NetClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            HttpClientHandler handler = new HttpClientHandler();
            handler.UseCookies = true;
            handler.CookieContainer = new CookieContainer();
            handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            handler.AllowAutoRedirect = true;

            SharedHttp = new HttpClient(handler);
            SharedHttp.Timeout = Timeout.InfiniteTimeSpan;
            SharedHttp.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
        }

        public static void Log(string msg)
        {
            lock (ConsoleLock)
            {
                Console.WriteLine(msg);
            }
        }

        public static void LogError(string msg)
        {
            lock (ConsoleLock)
            {
                Console.Error.WriteLine("[ERROR] " + msg);
            }
        }

        public static void ReplaceFile(string tmpPath, string destPath)
        {
            if (File.Exists(destPath))
            {
                File.Delete(destPath);
            }
            File.Move(tmpPath, destPath);
        }

        private static string GetGroupValue(Match m)
        {
            if (m == null || !m.Success)
            {
                return null;
            }
            if (m.Groups[1].Success)
            {
                return m.Groups[1].Value;
            }
            if (m.Groups[2].Success)
            {
                return m.Groups[2].Value;
            }
            if (m.Groups[3].Success)
            {
                return m.Groups[3].Value;
            }
            return null;
        }

        private static string TryBuildDriveConfirmUrl(string html)
        {
            if (string.IsNullOrEmpty(html))
            {
                return null;
            }

            Match formMatch = FormTagRegex.Match(html);
            if (!formMatch.Success)
            {
                return null;
            }

            Match actionMatch = ActionAttrRegex.Match(formMatch.Value);
            string actionRaw = GetGroupValue(actionMatch);
            if (string.IsNullOrEmpty(actionRaw))
            {
                return null;
            }

            string action = WebUtility.HtmlDecode(actionRaw);
            List<string> queryParts = new List<string>();

            MatchCollection inputs = InputTagRegex.Matches(html);
            for (int i = 0; i < inputs.Count; i++)
            {
                string tag = inputs[i].Value;
                string nameRaw = GetGroupValue(NameAttrRegex.Match(tag));
                if (string.IsNullOrEmpty(nameRaw))
                {
                    continue;
                }

                string valueRaw = GetGroupValue(ValueAttrRegex.Match(tag));
                string nameDecoded = WebUtility.HtmlDecode(nameRaw);
                string valueDecoded = valueRaw != null ? WebUtility.HtmlDecode(valueRaw) : string.Empty;

                queryParts.Add(Uri.EscapeDataString(nameDecoded) + "=" + Uri.EscapeDataString(valueDecoded));
            }

            if (queryParts.Count == 0)
            {
                return action;
            }

            string separator = action.Contains("?") ? "&" : "?";
            return action + separator + string.Join("&", queryParts.ToArray());
        }

        private static bool IsHtmlResponse(HttpResponseMessage response)
        {
            if (response.Content == null || response.Content.Headers == null || response.Content.Headers.ContentType == null)
            {
                return false;
            }
            string mediaType = response.Content.Headers.ContentType.MediaType;
            if (string.IsNullOrEmpty(mediaType))
            {
                return false;
            }
            return mediaType.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void SafeDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        public static async Task<bool> DownloadFileAsync(string url, string destPath, int timeoutSeconds, CancellationToken ct)
        {
            string dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string partPath = destPath + ".part";
            int maxAttempts = 3;

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                if (ct.IsCancellationRequested)
                {
                    return false;
                }

                SafeDeleteFile(partPath);

                try
                {
                    using (CancellationTokenSource readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        readCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

                        using (HttpResponseMessage initialResp = await SharedHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, readCts.Token).ConfigureAwait(false))
                        {
                            if (!initialResp.IsSuccessStatusCode)
                            {
                                throw new HttpRequestException(string.Format("HTTP {0} ({1})", (int)initialResp.StatusCode, initialResp.ReasonPhrase));
                            }

                            HttpResponseMessage activeResp = initialResp;
                            HttpResponseMessage confirmResp = null;

                            try
                            {
                                if (IsHtmlResponse(initialResp))
                                {
                                    string html = await initialResp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                    string confirmUrl = TryBuildDriveConfirmUrl(html);
                                    if (string.IsNullOrEmpty(confirmUrl))
                                    {
                                        throw new InvalidDataException("Unexpected HTML response without download form.");
                                    }

                                    readCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                                    confirmResp = await SharedHttp.GetAsync(confirmUrl, HttpCompletionOption.ResponseHeadersRead, readCts.Token).ConfigureAwait(false);
                                    if (!confirmResp.IsSuccessStatusCode)
                                    {
                                        throw new HttpRequestException(string.Format("HTTP {0} ({1}) on Drive confirm", (int)confirmResp.StatusCode, confirmResp.ReasonPhrase));
                                    }
                                    if (IsHtmlResponse(confirmResp))
                                    {
                                        throw new InvalidDataException("Unexpected HTML response after Drive confirmation.");
                                    }
                                    activeResp = confirmResp;
                                }

                                byte[] buffer = new byte[81920];
                                using (Stream contentStream = await activeResp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                using (FileStream fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                                {
                                    while (true)
                                    {
                                        readCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                                        int bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length, readCts.Token).ConfigureAwait(false);
                                        if (bytesRead <= 0)
                                        {
                                            break;
                                        }
                                        await fileStream.WriteAsync(buffer, 0, bytesRead, readCts.Token).ConfigureAwait(false);
                                    }
                                    await fileStream.FlushAsync(readCts.Token).ConfigureAwait(false);
                                }
                            }
                            finally
                            {
                                if (confirmResp != null)
                                {
                                    confirmResp.Dispose();
                                }
                            }
                        }
                    }

                    ReplaceFile(partPath, destPath);
                    return true;
                }
                catch (OperationCanceledException)
                {
                    SafeDeleteFile(partPath);
                    if (ct.IsCancellationRequested)
                    {
                        return false;
                    }
                    LogError(string.Format("Download timed out (attempt {0}/{1}): {2}", attempt + 1, maxAttempts, Path.GetFileName(destPath)));
                }
                catch (Exception ex)
                {
                    SafeDeleteFile(partPath);
                    LogError(string.Format("Download failed (attempt {0}/{1}) for {2}: {3}", attempt + 1, maxAttempts, Path.GetFileName(destPath), ex.Message));
                }

                if (attempt + 1 < maxAttempts)
                {
                    int delaySeconds = 2 * (attempt + 1);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(delaySeconds), ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return false;
                    }
                }
            }

            return false;
        }
    }
}
