using System.Collections.ObjectModel;
namespace OpenQA.Selenium
{
    public class By { public static By TagName(string s)=>new(); public static By XPath(string s)=>new(); public static By LinkText(string s)=>new(); public static By PartialLinkText(string s)=>new(); public static By CssSelector(string s)=>new(); public static By Id(string s)=>new(); }
    public interface ISearchContext { IWebElement FindElement(By by); ReadOnlyCollection<IWebElement> FindElements(By by); }
    public interface IWebElement : ISearchContext { string TagName{get;} string Text{get;} bool Enabled{get;} bool Selected{get;} bool Displayed{get;} void Clear(); void SendKeys(string text); void Submit(); void Click(); string GetAttribute(string attributeName); string GetDomAttribute(string n); string GetDomProperty(string n); string GetCssValue(string p); }
    public interface IWebDriver : ISearchContext, IDisposable { string Url{get;set;} string Title{get;} string PageSource{get;} string CurrentWindowHandle{get;} ReadOnlyCollection<string> WindowHandles{get;} void Close(); void Quit(); IOptions Manage(); INavigation Navigate(); ITargetLocator SwitchTo(); }
    public interface IJavaScriptExecutor { object ExecuteScript(string script, params object[] args); object ExecuteAsyncScript(string script, params object[] args); }
    public interface ITakesScreenshot { Screenshot GetScreenshot(); }
    public class Screenshot { public byte[] AsByteArray => Array.Empty<byte>(); public string AsBase64EncodedString => ""; }
    public interface ITargetLocator { IWebDriver Window(string windowName); IAlert Alert(); IWebDriver DefaultContent(); IWebDriver Frame(int i); }
    public interface IAlert { string Text{get;} void Accept(); void Dismiss(); void SendKeys(string t); }
    public interface IOptions { ICookieJar Cookies{get;} IWindow Window{get;} ITimeouts Timeouts(); }
    public interface ICookieJar { ReadOnlyCollection<Cookie> AllCookies{get;} }
    public class Cookie { public string Name=>""; public string Value=>""; public string Domain=>""; public string Path=>""; }
    public interface ITimeouts { TimeSpan ImplicitWait{get;set;} TimeSpan AsynchronousJavaScript{get;set;} TimeSpan PageLoad{get;set;} }
    public interface IWindow { void Maximize(); }
    public interface INavigation { void GoToUrl(string url); void Back(); void Refresh(); }
    public static class Keys { public const string Control=""; public const string Return=""; public const string Enter=""; }
    public class WebDriverException : Exception { public WebDriverException(){} public WebDriverException(string m):base(m){} }
    public class NotFoundException : WebDriverException {}
    public class NoSuchElementException : NotFoundException {}
    public class NoAlertPresentException : NotFoundException {}
    public class StaleElementReferenceException : WebDriverException {}
    public class WebDriverTimeoutException : WebDriverException {}
    public abstract class DriverService { public bool HideCommandPromptWindow{get;set;} public bool SuppressInitialDiagnosticInformation{get;set;} }
}
namespace OpenQA.Selenium.Support.UI
{
    public class DefaultWait<T> { public DefaultWait(T input){} public void IgnoreExceptionTypes(params Type[] exceptionTypes){} public TResult Until<TResult>(Func<T, TResult> condition) => condition(default); }
    public class WebDriverWait : DefaultWait<OpenQA.Selenium.IWebDriver> { public WebDriverWait(OpenQA.Selenium.IWebDriver driver, TimeSpan timeout):base(driver){} }
}
namespace OpenQA.Selenium.Edge
{
    public class EdgeOptions { public void AddArgument(string a){} public void AddArguments(params string[] a){} public void AddUserProfilePreference(string preferenceName, object preferenceValue){} public void AddExcludedArgument(string a){} }
    public sealed class EdgeDriverService : DriverService { public static EdgeDriverService CreateDefaultService()=>new(); public static EdgeDriverService CreateDefaultService(string driverPath)=>new(); }
    public class EdgeDriver : IWebDriver, IJavaScriptExecutor, ITakesScreenshot
    {
        public EdgeDriver(EdgeDriverService service, EdgeOptions options, TimeSpan commandTimeout){ var e = Environment.GetEnvironmentVariable("STUB_EDGE_ESPERA"); if (e != null) Thread.Sleep(int.Parse(e)); throw new WebDriverException("stub: msedgedriver not found"); }
        public string Url{get;set;} public string Title=>""; public string PageSource=>""; public string CurrentWindowHandle=>""; public System.Collections.ObjectModel.ReadOnlyCollection<string> WindowHandles=>null;
        public void Close(){} public void Quit(){} public IOptions Manage()=>null; public INavigation Navigate()=>null; public ITargetLocator SwitchTo()=>null; public void Dispose(){}
        public IWebElement FindElement(By by)=>null; public System.Collections.ObjectModel.ReadOnlyCollection<IWebElement> FindElements(By by)=>null;
        public object ExecuteScript(string script, params object[] args)=>null; public object ExecuteAsyncScript(string script, params object[] args)=>null; public Screenshot GetScreenshot()=>null;
    }
}
