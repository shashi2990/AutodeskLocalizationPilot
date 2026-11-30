
using System;
using System.IO;
using System.Linq;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Support.UI;

namespace AutodeskLocalizationPilot.Utilities;

public sealed record BrowserLinkResult(
    string Url,
    string Status,
    string FinalUrl,
    string PageTitle,
    string Reason);

public static class BrowserLinkVerifier
{
    public static BrowserLinkResult Verify(
        string url,
        string screenshotPath)
    {
        // ==========================================
        // 1. Validate URL
        // ==========================================

        if (!Uri.TryCreate(
                url,
                UriKind.Absolute,
                out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp &&
             uri.Scheme != Uri.UriSchemeHttps))
        {
            return new BrowserLinkResult(
                url,
                "FAIL",
                "",
                "",
                "Invalid HTTP/HTTPS URL.");
        }

        // ==========================================
        // 2. Configure Chrome
        // ==========================================

        var options = new ChromeOptions();

        bool isHeadless =
            string.Equals(
                Environment.GetEnvironmentVariable("HEADLESS"),
                "true",
                StringComparison.OrdinalIgnoreCase);

        if (isHeadless)
        {
            options.AddArgument("--headless=new");
            options.AddArgument("--window-size=1920,1080");
        }
        else
        {
            // Launch Chrome maximized.
            options.AddArgument("--start-maximized");
        }

        // Keep SSL certificate verification enabled.

        // ==========================================
        // 3. Launch Browser
        // ==========================================

        IWebDriver? browser = null;

        try
        {
            browser = new ChromeDriver(ChromeDriverService.CreateDefaultService(),
                options, TimeSpan.FromSeconds(90));

            if (!isHeadless)
            {
                browser.Manage().Window.Maximize();
            }

            browser.Manage().Timeouts().PageLoad =
                TimeSpan.FromSeconds(30);

            // ======================================
            // 4. Navigate to Link
            // ======================================

            browser.Navigate().GoToUrl(url);

            var wait = new WebDriverWait(
                browser,
                TimeSpan.FromSeconds(15));

            wait.PollingInterval =
                TimeSpan.FromMilliseconds(500);
            wait.IgnoreExceptionTypes(typeof(StaleElementReferenceException));

            wait.Until(d =>
            {
                try
                {
                    var state = ((IJavaScriptExecutor)d)
                        .ExecuteScript(
                            "return document.readyState")
                        ?.ToString();

                    return state == "complete";
                }
                catch (WebDriverException)
                {
                    return false;
                }
            });

            // ======================================
            // 5. Capture Page Information
            // ======================================

            string finalUrl = browser.Url;
            string pageTitle = browser.Title;

            string bodyText =
                ((IJavaScriptExecutor)browser)
                .ExecuteScript(
                    "return document.body " +
                    "? document.body.innerText : '';")
                ?.ToString() ?? "";

            // The real HTTP status of the document the browser ended up on
            // (Navigation Timing Level 2, Chrome 109+). 0 means "not reported".
            int httpStatus = ReadNavigationStatus(browser);

            string pageContent =
                (pageTitle + " " + bodyText)
                .ToLowerInvariant();

            // ======================================
            // 6. Detect Browser / Error Pages
            // ======================================

            bool browserError =
                finalUrl.StartsWith(
                    "chrome-error://",
                    StringComparison.OrdinalIgnoreCase);

            string[] errorIndicators =
            {
                "this site can't be reached",
                "this page isn’t working",
                "err_name_not_resolved",
                "err_connection",
                "404 not found",
                "page not found",
                "seite nicht gefunden",
                "403 forbidden",
                "access denied"
            };

            bool errorContent = errorIndicators.Any(
                indicator =>
                    pageContent.Contains(
                        indicator,
                        StringComparison.OrdinalIgnoreCase));

            bool hasVisibleContent =
                bodyText.Trim().Length > 50;

            // ======================================
            // 7. Capture Screenshot
            // ======================================

            try
            {
                var directory =
                    Path.GetDirectoryName(screenshotPath);

                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                ((ITakesScreenshot)browser)
                    .GetScreenshot()
                    .SaveAsFile(screenshotPath);
            }
            catch (WebDriverException ex)
            {
                // Screenshot failure should not hide
                // the actual hyperlink validation result.
                Console.WriteLine(
                    $"Screenshot failed for {url}: {ex.Message}");
            }
            catch (IOException ex)
            {
                Console.WriteLine(
                    $"Screenshot file error: {ex.Message}");
            }

            // ======================================
            // 8. Determine Result
            // ======================================

            if (browserError)
            {
                return new BrowserLinkResult(
                    url,
                    "FAIL",
                    finalUrl,
                    pageTitle,
                    "Chrome displayed a navigation error.");
            }

            if (httpStatus is >= 400 and not (401 or 403 or 429))
            {
                return new BrowserLinkResult(
                    url,
                    "FAIL",
                    finalUrl,
                    pageTitle,
                    $"Browser received HTTP {httpStatus}.");
            }

            if (httpStatus is 401 or 403 or 429)
            {
                return new BrowserLinkResult(
                    url,
                    "REVIEW",
                    finalUrl,
                    pageTitle,
                    $"Browser received HTTP {httpStatus} (access restricted or rate-limited).");
            }

            if (errorContent)
            {
                return new BrowserLinkResult(
                    url,
                    "REVIEW",
                    finalUrl,
                    pageTitle,
                    "Page contains possible HTTP error text.");
            }

            if (!hasVisibleContent)
            {
                return new BrowserLinkResult(
                    url,
                    "REVIEW",
                    finalUrl,
                    pageTitle,
                    "Page loaded but visible content " +
                    "was insufficient for verification.");
            }

            return new BrowserLinkResult(
                url,
                "PASS",
                finalUrl,
                pageTitle,
                "Browser navigation succeeded and " +
                "visible page content was found.");
        }

        // ==========================================
        // 9. Handle Navigation Failures
        // ==========================================

        catch (WebDriverTimeoutException ex)
        {
            return new BrowserLinkResult(
                url,
                "REVIEW",
                SafeGetUrl(browser),
                SafeGetTitle(browser),
                "Browser navigation timed out: " +
                ex.Message);
        }
        catch (WebDriverException ex) when (IsNetworkError(ex.Message))
        {
            // ChromeDriver throws on net::ERR_* (DNS failure, refused connection, ...)
            // instead of leaving the browser on a chrome-error:// page.
            return new BrowserLinkResult(
                url,
                "FAIL",
                SafeGetUrl(browser),
                SafeGetTitle(browser),
                "Browser navigation failed: " +
                ex.Message);
        }
        catch (WebDriverException ex)
        {
            return new BrowserLinkResult(
                url,
                "REVIEW",
                SafeGetUrl(browser),
                SafeGetTitle(browser),
                "Browser/WebDriver error: " +
                ex.Message);
        }
        catch (Exception ex)
        {
            return new BrowserLinkResult(
                url,
                "REVIEW",
                SafeGetUrl(browser),
                SafeGetTitle(browser),
                "Unexpected verification error: " +
                ex.Message);
        }
        finally
        {
            // ======================================
            // 10. Safe Browser Cleanup
            // ======================================

            if (browser != null)
            {
                try
                {
                    browser.Quit();
                }
                catch (WebDriverException)
                {
                    // Ignore cleanup errors.
                }

                try
                {
                    browser.Dispose();
                }
                catch (Exception)
                {
                    // Ignore cleanup errors.
                }
            }
        }
    }

    internal static bool IsNetworkError(string? message) =>
        !string.IsNullOrEmpty(message) &&
        message.Contains("net::ERR_", StringComparison.OrdinalIgnoreCase) &&
        !message.Contains("net::ERR_ABORTED", StringComparison.OrdinalIgnoreCase);

    private static int ReadNavigationStatus(IWebDriver browser)
    {
        try
        {
            var value = ((IJavaScriptExecutor)browser).ExecuteScript(
                "const n = performance.getEntriesByType('navigation')[0];" +
                "return n && typeof n.responseStatus === 'number' ? n.responseStatus : 0;");
            return value is long l ? (int)l : int.TryParse(value?.ToString(), out var i) ? i : 0;
        }
        catch (WebDriverException)
        {
            return 0;
        }
    }

    // ==========================================
    // Safe URL Access
    // ==========================================

    private static string SafeGetUrl(IWebDriver? browser)
    {
        if (browser == null)
            return "";

        try
        {
            return browser.Url;
        }
        catch (WebDriverException)
        {
            return "";
        }
    }

    // ==========================================
    // Safe Title Access
    // ==========================================

    private static string SafeGetTitle(IWebDriver? browser)
    {
        if (browser == null)
            return "";

        try
        {
            return browser.Title;
        }
        catch (WebDriverException)
        {
            return "";
        }
    }
}
