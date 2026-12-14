Put the Microsoft Edge WebView2 SDK files into lib\webview2 before running build.cmd:

  lib\webview2\Microsoft.Web.WebView2.Core.dll
  lib\webview2\Microsoft.Web.WebView2.WinForms.dll
  lib\webview2\x64\WebView2Loader.dll
  lib\webview2\x86\WebView2Loader.dll
  lib\webview2\LICENSE.txt
  lib\webview2\NOTICE.txt

They come from the NuGet package Microsoft.Web.WebView2 (https://www.nuget.org/packages/Microsoft.Web.WebView2):
the two managed files from lib\net462, the loaders from runtimes\win-x64\native and runtimes\win-x86\native, the
licence and the notice from the package's root. A .nupkg file is a zip archive. The package is Microsoft's, under a
BSD-style licence that allows passing the files on with a program; they are not part of this repository.

The Connector uses the control to draw the 3D view of a STEP file inside its own window. On a computer without the
WebView2 runtime the same view opens in the browser instead.
