using System.Runtime.InteropServices;

namespace PdfX.Core.Interop;

// Bindings for the subset of the PDFium C API used by PdfX.Core (headers of
// bblanchon.PDFium.Win32 160.0.8179). Windows is LLP64, so C `unsigned long` is 32-bit (uint).
// Every function here must only be called on the PDFium owner thread.
internal static unsafe partial class Pdfium
{
    private const string Lib = "pdfium";

    public const int FPDF_ERR_FILE = 2;
    public const int FPDF_ERR_FORMAT = 3;
    public const int FPDF_ERR_PASSWORD = 4;
    public const int FPDF_ERR_SECURITY = 5;
    public const int FPDF_ERR_PAGE = 6;

    public const int FPDF_ANNOT = 0x01;
    public const int FPDF_LCD_TEXT = 0x02;
    public const int FPDF_PRINTING = 0x800;

    public const int FORMTYPE_NONE = 0;
    public const int FORMTYPE_ACRO_FORM = 1;
    public const int FPDF_FORMFIELD_PUSHBUTTON = 1;
    public const int FPDF_FORMFIELD_CHECKBOX = 2;
    public const int FPDF_FORMFIELD_RADIOBUTTON = 3;
    public const int FPDF_FORMFIELD_COMBOBOX = 4;
    public const int FPDF_FORMFIELD_LISTBOX = 5;
    public const int FPDF_FORMFIELD_TEXTFIELD = 6;
    public const int FPDF_FORMFIELD_SIGNATURE = 7;
    public const int FPDF_FORMFLAG_READONLY = 1 << 0;
    public const int FPDF_FORMFLAG_TEXT_MULTILINE = 1 << 12;
    public const int FPDF_FORMFLAG_TEXT_PASSWORD = 1 << 13;
    public const int FPDF_FORMFLAG_TEXT_FILESELECT = 1 << 20; // not named in the headers (ISO 32000-1, table 228)
    public const int FPDF_FORMFLAG_CHOICE_EDIT = 1 << 18;
    public const int FPDF_FORMFLAG_CHOICE_MULTI_SELECT = 1 << 21;
    public const int FPDF_ANNOT_AACTION_KEY_STROKE = 12;
    public const int FPDF_ANNOT_AACTION_CALCULATE = 15;
    public const int FWL_VKEY_Tab = 0x09;

    public const int FLAT_PRINT = 1;
    public const uint FPDF_NO_INCREMENTAL = 1 << 1;

    public const int FPDF_ANNOT_HIGHLIGHT = 9;
    public const int FPDF_ANNOT_WIDGET = 20;
    public const int FPDF_ANNOT_FLAG_INVISIBLE = 1 << 0;
    public const int FPDF_ANNOT_FLAG_HIDDEN = 1 << 1;
    public const int FPDF_ANNOT_FLAG_PRINT = 1 << 2;
    public const int FPDF_ANNOT_FLAG_NOVIEW = 1 << 5;
    public const int FPDF_ANNOT_FLAG_READONLY = 1 << 6;
    public const int FPDFANNOT_COLORTYPE_Color = 0;

    public const int FPDFBitmap_BGRA = 4;

    public const uint PDFACTION_GOTO = 1;
    public const uint PDFACTION_URI = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct FPDF_LIBRARY_CONFIG
    {
        public int version;
        public nint m_pUserFontPaths;
        public nint m_pIsolate;
        public uint m_v8EmbedderSlot;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FPDF_FILEACCESS
    {
        public uint m_FileLen;
        public delegate* unmanaged<nint, uint, byte*, uint, int> m_GetBlock;
        public nint m_Param;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_MATRIX
    {
        public float a, b, c, d, e, f;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_RECTF
    {
        public float left, top, right, bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_SIZEF
    {
        public float width, height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_QUADPOINTSF
    {
        // Top-left, top-right, bottom-left, bottom-right, in page user space.
        public float x1, y1, x2, y2, x3, y3, x4, y4;
    }

    /// <summary>
    /// Version 1 of the structure as compiled without XFA; the fields after <c>xfa_disabled</c> are
    /// only read by version 2 and stay zero. PDFium checks every callback for null before using it.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FPDF_FORMFILLINFO
    {
        public int version;
        public nint Release, FFI_Invalidate, FFI_OutputSelectedRect, FFI_SetCursor, FFI_SetTimer, FFI_KillTimer,
            FFI_GetLocalTime, FFI_OnChange, FFI_GetPage, FFI_GetCurrentPage, FFI_GetRotation, FFI_ExecuteNamedAction,
            FFI_SetTextFieldFocus, FFI_DoURIAction, FFI_DoGoToAction, m_pJsPlatform;
        public int xfa_disabled;
        public nint FFI_DisplayCaret, FFI_GetCurrentPageIndex, FFI_SetCurrentPage, FFI_GotoURL, FFI_GetPageViewRect,
            FFI_PageEvent, FFI_PopupMenu, FFI_OpenFile, FFI_EmailTo, FFI_UploadTo, FFI_GetPlatform, FFI_GetLanguage,
            FFI_DownloadFromURL, FFI_PostRequestURL, FFI_PutRequestURL, FFI_OnFocusChange, FFI_DoURIActionWithKeyboardModifier;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FPDF_FILEWRITE
    {
        public int version;
        public delegate* unmanaged<FPDF_FILEWRITE*, void*, uint, int> WriteBlock;
        public nint Target; // ours: PDFium only looks at the fields above
    }

    // fpdfview.h
    [LibraryImport(Lib)] public static partial void FPDF_InitLibraryWithConfig(FPDF_LIBRARY_CONFIG* config);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint FPDF_LoadCustomDocument(FPDF_FILEACCESS* fileAccess, string? password);
    [LibraryImport(Lib)] public static partial uint FPDF_GetLastError();
    [LibraryImport(Lib)] public static partial void FPDF_CloseDocument(nint document);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageCount(nint document);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageSizeByIndexF(nint document, int pageIndex, FS_SIZEF* size);
    [LibraryImport(Lib)] public static partial nint FPDF_LoadPage(nint document, int pageIndex);
    [LibraryImport(Lib)] public static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageWidthF(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageHeightF(nint page);
    [LibraryImport(Lib)]
    public static partial int FPDF_PageToDevice(nint page, int startX, int startY, int sizeX, int sizeY, int rotate,
        double pageX, double pageY, int* deviceX, int* deviceY);
    [LibraryImport(Lib)] public static partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);
    [LibraryImport(Lib)] public static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Lib)] public static partial void FPDFBitmap_Destroy(nint bitmap);
    [LibraryImport(Lib)]
    public static partial void FPDF_RenderPageBitmapWithMatrix(nint bitmap, nint page, FS_MATRIX* matrix, FS_RECTF* clipping, int flags);

    [LibraryImport(Lib)]
    public static partial int FPDF_RenderPage(nint hdc, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    [LibraryImport(Lib)] public static partial int FPDF_GetFileVersion(nint document, int* version);
    [LibraryImport(Lib)] public static partial uint FPDF_GetDocPermissions(nint document);
    [LibraryImport(Lib)] public static partial int FPDF_GetSecurityHandlerRevision(nint document);

    // fpdf_formfill.h
    [LibraryImport(Lib)] public static partial int FPDF_GetFormType(nint document);
    [LibraryImport(Lib)] public static partial nint FPDFDOC_InitFormFillEnvironment(nint document, FPDF_FORMFILLINFO* info);
    [LibraryImport(Lib)] public static partial void FPDFDOC_ExitFormFillEnvironment(nint form);
    [LibraryImport(Lib)] public static partial void FORM_OnAfterLoadPage(nint page, nint form);
    [LibraryImport(Lib)] public static partial void FORM_OnBeforeClosePage(nint page, nint form);
    [LibraryImport(Lib)]
    public static partial void FPDF_FFLDraw(nint form, nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [LibraryImport(Lib)] public static partial int FORM_OnKeyDown(nint form, nint page, int keyCode, int modifier);
    [LibraryImport(Lib)] public static partial int FORM_OnChar(nint form, nint page, int character, int modifier);
    [LibraryImport(Lib)] public static partial int FORM_SelectAllText(nint form, nint page);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf16)]
    public static partial void FORM_ReplaceSelection(nint form, nint page, string text);
    [LibraryImport(Lib)] public static partial uint FORM_GetFocusedText(nint form, nint page, void* buffer, uint bufLen);
    [LibraryImport(Lib)] public static partial int FORM_SetIndexSelected(nint form, nint page, int index, int selected);
    [LibraryImport(Lib)] public static partial int FORM_ForceToKillFocus(nint form);
    [LibraryImport(Lib)] public static partial int FORM_GetFocusedAnnot(nint form, int* pageIndex, nint* annot);
    [LibraryImport(Lib)] public static partial int FORM_SetFocusedAnnot(nint form, nint annot);

    // fpdf_signature.h
    [LibraryImport(Lib)] public static partial int FPDF_GetSignatureCount(nint document);
    [LibraryImport(Lib)] public static partial nint FPDF_GetSignatureObject(nint document, int index);
    [LibraryImport(Lib)] public static partial uint FPDFSignatureObj_GetContents(nint signature, void* buffer, uint bufLen);

    // fpdf_flatten.h, fpdf_save.h
    [LibraryImport(Lib)] public static partial int FPDFPage_Flatten(nint page, int flag);
    [LibraryImport(Lib)] public static partial int FPDF_SaveAsCopy(nint document, FPDF_FILEWRITE* fileWrite, uint flags);

    // fpdf_annot.h
    [LibraryImport(Lib)] public static partial nint FPDFPage_CreateAnnot(nint page, int subtype);
    [LibraryImport(Lib)] public static partial void FPDFPage_CloseAnnot(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetColor(nint annot, int type, uint r, uint g, uint b, uint a);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_AppendAttachmentPoints(nint annot, FS_QUADPOINTSF* quad);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetRect(nint annot, FS_RECTF* rect);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetFlags(nint annot, int flags);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int FPDFAnnot_SetStringValue(nint annot, string key, [MarshalAs(UnmanagedType.LPWStr)] string value);

    [LibraryImport(Lib)] public static partial int FPDFPage_GetAnnotCount(nint page);
    [LibraryImport(Lib)] public static partial nint FPDFPage_GetAnnot(nint page, int index);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetAnnotIndex(nint page, nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetSubtype(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetRect(nint annot, FS_RECTF* rect);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetFlags(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetFormFieldType(nint form, nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetFormFieldFlags(nint form, nint annot);
    [LibraryImport(Lib)] public static partial uint FPDFAnnot_GetFormFieldName(nint form, nint annot, void* buffer, uint bufLen);
    [LibraryImport(Lib)] public static partial uint FPDFAnnot_GetFormFieldAlternateName(nint form, nint annot, void* buffer, uint bufLen);
    [LibraryImport(Lib)] public static partial uint FPDFAnnot_GetFormFieldValue(nint form, nint annot, void* buffer, uint bufLen);
    [LibraryImport(Lib)] public static partial uint FPDFAnnot_GetFormFieldExportValue(nint form, nint annot, void* buffer, uint bufLen);
    [LibraryImport(Lib)]
    public static partial uint FPDFAnnot_GetFormAdditionalActionJavaScript(nint form, nint annot, int trigger, void* buffer, uint bufLen);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetOptionCount(nint form, nint annot);
    [LibraryImport(Lib)] public static partial uint FPDFAnnot_GetOptionLabel(nint form, nint annot, int index, void* buffer, uint bufLen);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_IsOptionSelected(nint form, nint annot, int index);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetFontSize(nint form, nint annot, float* size);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_IsChecked(nint form, nint annot);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int FPDFAnnot_GetNumberValue(nint annot, string key, float* value);

    // fpdf_edit.h
    [LibraryImport(Lib)] public static partial int FPDFPage_GetRotation(nint page);

    // fpdf_text.h
    [LibraryImport(Lib)] public static partial nint FPDFText_LoadPage(nint page);
    [LibraryImport(Lib)] public static partial void FPDFText_ClosePage(nint textPage);
    [LibraryImport(Lib)] public static partial int FPDFText_CountChars(nint textPage);
    [LibraryImport(Lib)] public static partial uint FPDFText_GetUnicode(nint textPage, int index);
    [LibraryImport(Lib)] public static partial int FPDFText_IsGenerated(nint textPage, int index);
    [LibraryImport(Lib)]
    public static partial int FPDFText_GetCharBox(nint textPage, int index, double* left, double* right, double* bottom, double* top);
    [LibraryImport(Lib)] public static partial int FPDFText_GetLooseCharBox(nint textPage, int index, FS_RECTF* rect);
    [LibraryImport(Lib)] public static partial nint FPDFLink_LoadWebLinks(nint textPage);
    [LibraryImport(Lib)] public static partial int FPDFLink_CountWebLinks(nint linkPage);
    [LibraryImport(Lib)] public static partial int FPDFLink_GetURL(nint linkPage, int linkIndex, ushort* buffer, int bufLen);
    [LibraryImport(Lib)] public static partial int FPDFLink_CountRects(nint linkPage, int linkIndex);
    [LibraryImport(Lib)]
    public static partial int FPDFLink_GetRect(nint linkPage, int linkIndex, int rectIndex, double* left, double* top, double* right, double* bottom);
    [LibraryImport(Lib)] public static partial void FPDFLink_CloseWebLinks(nint linkPage);

    // fpdf_doc.h
    [LibraryImport(Lib)] public static partial int FPDFLink_Enumerate(nint page, int* startPos, nint* linkAnnot);
    [LibraryImport(Lib)] public static partial nint FPDFLink_GetDest(nint document, nint link);
    [LibraryImport(Lib)] public static partial nint FPDFLink_GetAction(nint link);
    [LibraryImport(Lib)] public static partial int FPDFLink_GetAnnotRect(nint link, FS_RECTF* rect);
    [LibraryImport(Lib)] public static partial uint FPDFAction_GetType(nint action);
    [LibraryImport(Lib)] public static partial nint FPDFAction_GetDest(nint document, nint action);
    [LibraryImport(Lib)] public static partial uint FPDFAction_GetURIPath(nint document, nint action, void* buffer, uint bufLen);
    [LibraryImport(Lib)] public static partial int FPDFDest_GetDestPageIndex(nint document, nint dest);
    [LibraryImport(Lib)]
    public static partial int FPDFDest_GetLocationInPage(nint dest, int* hasX, int* hasY, int* hasZoom, float* x, float* y, float* zoom);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetFirstChild(nint document, nint bookmark);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetNextSibling(nint document, nint bookmark);
    [LibraryImport(Lib)] public static partial uint FPDFBookmark_GetTitle(nint bookmark, void* buffer, uint bufLen);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetDest(nint document, nint bookmark);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetAction(nint bookmark);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial uint FPDF_GetMetaText(nint document, string tag, void* buffer, uint bufLen);
    [LibraryImport(Lib)] public static partial uint FPDF_GetPageLabel(nint document, int pageIndex, void* buffer, uint bufLen);
}
