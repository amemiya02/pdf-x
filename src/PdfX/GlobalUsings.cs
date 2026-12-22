global using PdfX.Workspace;
global using PdfX.Workspace.Commands;
global using PdfX.Workspace.Launch;
global using PdfX.Workspace.Navigation;
global using PdfX.Workspace.Notes;
global using PdfX.Workspace.Recent;
global using PdfX.Workspace.Settings;
global using PdfX.Workspace.SyncTex;
global using PdfX.Workspace.Vim;
global using PdfX.Workspace.Updates;

// PdfX.Workspace.Session and PdfX.Viewer both define ZoomMode and ViewAnchor (persisted DTO vs
// live value), so the session types come in by alias instead of by namespace.
global using SessionState = PdfX.Workspace.Session.SessionState;
global using SessionStore = PdfX.Workspace.Session.SessionStore;
global using TabState = PdfX.Workspace.Session.TabState;
global using WindowPlacement = PdfX.Workspace.Session.WindowPlacement;
global using SplitOrientation = PdfX.Workspace.Session.SplitOrientation;
global using SessionZoomMode = PdfX.Workspace.Session.ZoomMode;
global using SessionAnchor = PdfX.Workspace.Session.ViewAnchor;

// Microsoft.UI.Xaml.Controls also has a ZoomMode; in this app the name always means the viewer's.
global using ZoomMode = PdfX.Viewer.ZoomMode;

// Native AOT keeps the type a WinRT object is cast to only where this says so; see Resource.cs.
global using DynamicWindowsRuntimeCastAttribute = WinRT.DynamicWindowsRuntimeCastAttribute;
