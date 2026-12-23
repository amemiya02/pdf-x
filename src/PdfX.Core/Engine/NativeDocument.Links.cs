using System.Text;
using PdfX.Core.Interop;

namespace PdfX.Core.Engine;

internal sealed unsafe partial class NativeDocument
{
    private const int MaxLinksPerPage = 10_000;
    private const int MaxOutlineNodes = 20_000;
    private const int MaxOutlineDepth = 64;

    public IReadOnlyList<PageLink> ReadLinks(int pageIndex)
    {
        LoadedPage page = GetPage(pageIndex);
        var links = new List<PageLink>();

        int position = 0;
        nint link;
        for (int guard = 0; guard < MaxLinksPerPage && Pdfium.FPDFLink_Enumerate(page.Handle, &position, &link) != 0; guard++)
        {
            Pdfium.FS_RECTF r;
            if (link == 0 || Pdfium.FPDFLink_GetAnnotRect(link, &r) == 0)
                continue;
            PdfRect bounds = page.Geometry.ToTopLeft(r.left, r.top, r.right, r.bottom);

            PageTarget? target = null;
            string? uri = null;
            nint dest = Pdfium.FPDFLink_GetDest(_handle, link);
            if (dest != 0)
                target = ReadTarget(dest);
            else
                (target, uri) = ReadAction(Pdfium.FPDFLink_GetAction(link));

            if (target is not null || uri is not null)
                links.Add(new PageLink(bounds, target, uri));
        }

        AddWebLinks(page, links);
        return links;
    }

    /// <summary>Adds URLs PDFium detects in plain text unless an annotation already covers them.</summary>
    private void AddWebLinks(LoadedPage page, List<PageLink> links)
    {
        nint webLinks = Pdfium.FPDFLink_LoadWebLinks(GetTextPage(page));
        if (webLinks == 0)
            return;
        try
        {
            int annotationCount = links.Count;
            int count = Pdfium.FPDFLink_CountWebLinks(webLinks);
            for (int i = 0; i < count; i++)
            {
                int length = Pdfium.FPDFLink_GetURL(webLinks, i, null, 0);
                if (length <= 1)
                    continue;
                var buffer = new char[length];
                fixed (char* p = buffer)
                    Pdfium.FPDFLink_GetURL(webLinks, i, (ushort*)p, length);
                string url = new string(buffer, 0, length - 1).TrimEnd('\0');
                if (url.Length == 0)
                    continue;

                int rects = Pdfium.FPDFLink_CountRects(webLinks, i);
                for (int j = 0; j < rects; j++)
                {
                    double left, top, right, bottom;
                    if (Pdfium.FPDFLink_GetRect(webLinks, i, j, &left, &top, &right, &bottom) == 0)
                        continue;
                    PdfRect bounds = page.Geometry.ToTopLeft(left, top, right, bottom);
                    if (!IsCovered(bounds, links, annotationCount))
                        links.Add(new PageLink(bounds, null, url));
                }
            }
        }
        finally
        {
            Pdfium.FPDFLink_CloseWebLinks(webLinks);
        }
    }

    private static bool IsCovered(PdfRect bounds, List<PageLink> links, int count)
    {
        var center = new PdfPoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        for (int i = 0; i < count; i++)
            if (links[i].Bounds.Contains(center))
                return true;
        return false;
    }

    public IReadOnlyList<OutlineNode> ReadOutline()
    {
        int budget = MaxOutlineNodes;
        return ReadOutlineChildren(0, 0, [], ref budget);
    }

    private List<OutlineNode> ReadOutlineChildren(nint parent, int depth, HashSet<nint> visited, ref int budget)
    {
        var nodes = new List<OutlineNode>();
        if (depth > MaxOutlineDepth)
            return nodes;

        for (nint item = Pdfium.FPDFBookmark_GetFirstChild(_handle, parent);
             item != 0 && budget > 0;
             item = Pdfium.FPDFBookmark_GetNextSibling(_handle, item))
        {
            if (!visited.Add(item))
                break; // malformed outline with a cycle
            budget--;

            nint dest = Pdfium.FPDFBookmark_GetDest(_handle, item);
            PageTarget? target = dest != 0 ? ReadTarget(dest) : ReadAction(Pdfium.FPDFBookmark_GetAction(item)).Target;

            var children = ReadOutlineChildren(item, depth + 1, visited, ref budget);
            nodes.Add(new OutlineNode(ReadBookmarkTitle(item), target, children));
        }
        return nodes;
    }

    private static string ReadBookmarkTitle(nint bookmark)
    {
        uint bytes = Pdfium.FPDFBookmark_GetTitle(bookmark, null, 0);
        if (bytes <= 2)
            return string.Empty;
        var buffer = new byte[bytes];
        fixed (byte* p = buffer)
            Pdfium.FPDFBookmark_GetTitle(bookmark, p, bytes);
        return DecodeUtf16(buffer).Trim();
    }

    private (PageTarget? Target, string? Uri) ReadAction(nint action)
    {
        if (action == 0)
            return (null, null);
        switch (Pdfium.FPDFAction_GetType(action))
        {
            case Pdfium.PDFACTION_GOTO:
                nint dest = Pdfium.FPDFAction_GetDest(_handle, action);
                return (dest != 0 ? ReadTarget(dest) : null, null);
            case Pdfium.PDFACTION_URI:
                uint bytes = Pdfium.FPDFAction_GetURIPath(_handle, action, null, 0);
                if (bytes <= 1)
                    return (null, null);
                var buffer = new byte[bytes];
                fixed (byte* p = buffer)
                    Pdfium.FPDFAction_GetURIPath(_handle, action, p, bytes);
                string uri = Encoding.UTF8.GetString(buffer, 0, (int)bytes - 1).TrimEnd('\0').Trim();
                return (null, uri.Length == 0 ? null : uri);
            default:
                return (null, null);
        }
    }

    private PageTarget? ReadTarget(nint dest)
    {
        int pageIndex = Pdfium.FPDFDest_GetDestPageIndex(_handle, dest);
        if ((uint)pageIndex >= (uint)PageCount)
            return null;

        int hasX, hasY, hasZoom;
        float x, y, zoom;
        if (Pdfium.FPDFDest_GetLocationInPage(dest, &hasX, &hasY, &hasZoom, &x, &y, &zoom) == 0)
            return new PageTarget(pageIndex);
        return new PageTarget(pageIndex)
        {
            UserX = hasX != 0 ? x : null,
            UserY = hasY != 0 ? y : null,
            Zoom = hasZoom != 0 && zoom > 0 ? zoom : null,
        };
    }

    /// <summary>Loads the page, which whoever goes there is about to need anyway.</summary>
    public PdfDestination Resolve(PageTarget target)
    {
        PageGeometry geometry = GetPage(target.PageIndex).Geometry;
        PdfPoint p = geometry.ToTopLeft(target.UserX ?? 0, target.UserY ?? 0);
        // On quarter-turned pages user-space y drives the top-left X axis and vice versa.
        bool swapped = (geometry.Rotation & 1) != 0;
        bool knowX = (swapped ? target.UserY : target.UserX) is not null;
        bool knowY = (swapped ? target.UserX : target.UserY) is not null;
        return new PdfDestination(target.PageIndex,
            knowX ? Math.Clamp(p.X, 0, geometry.Width) : null,
            knowY ? Math.Clamp(p.Y, 0, geometry.Height) : null,
            target.Zoom);
    }
}
