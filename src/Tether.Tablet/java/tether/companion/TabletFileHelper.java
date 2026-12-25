package tether.companion;

import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.ContentValues;
import android.content.Context;
import android.database.Cursor;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.provider.MediaStore;
import android.provider.OpenableColumns;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.util.Locale;

/**
 * Modular Android clipboard and MediaStore/Downloads file drop helper.
 * Saves downloaded PC files directly into public Downloads on Android 10+ with zero extra permissions.
 */
final class TabletFileHelper {
    private TabletFileHelper() {
    }

    static final class DownloadTarget {
        final OutputStream stream;
        final String folderLabel;

        DownloadTarget(OutputStream stream, String folderLabel) {
            this.stream = stream;
            this.folderLabel = folderLabel;
        }
    }

    static void writeClipboard(Context context, String text) {
        ClipboardManager cb = (ClipboardManager) context.getSystemService(Context.CLIPBOARD_SERVICE);
        if (cb != null) {
            cb.setPrimaryClip(ClipData.newPlainText("Tether", text == null ? "" : text));
        }
    }

    static String readClipboard(Context context) {
        ClipboardManager cb = (ClipboardManager) context.getSystemService(Context.CLIPBOARD_SERVICE);
        if (cb == null || !cb.hasPrimaryClip()) return "";
        ClipData clip = cb.getPrimaryClip();
        if (clip == null || clip.getItemCount() <= 0) return "";
        CharSequence cs = clip.getItemAt(0).coerceToText(context);
        return cs == null ? "" : cs.toString();
    }

    static String queryDisplayName(Context context, Uri uri) {
        Cursor cursor = null;
        try {
            cursor = context.getContentResolver().query(uri, new String[]{OpenableColumns.DISPLAY_NAME}, null, null, null);
            if (cursor != null && cursor.moveToFirst()) {
                String name = cursor.getString(0);
                if (name != null && !name.trim().isEmpty()) return name.trim();
            }
        } catch (Exception ignored) {
        } finally {
            if (cursor != null) cursor.close();
        }
        String last = uri.getLastPathSegment();
        return (last != null && !last.isEmpty()) ? last : "tablet-file.bin";
    }

    static DownloadTarget openDownloadTarget(Context context, String fileName) throws IOException {
        if (Build.VERSION.SDK_INT >= 29) {
            ContentValues values = new ContentValues();
            values.put(MediaStore.Downloads.DISPLAY_NAME, fileName);
            values.put(MediaStore.Downloads.MIME_TYPE, guessMimeType(fileName));
            Uri uri = context.getContentResolver().insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values);
            if (uri == null) throw new IOException("Could not create file in Downloads.");
            OutputStream out = context.getContentResolver().openOutputStream(uri);
            if (out == null) throw new IOException("Could not open Downloads stream.");
            return new DownloadTarget(out, "Downloads");
        }

        File dir = context.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS);
        if (dir == null) dir = context.getFilesDir();
        if (!dir.exists()) dir.mkdirs();
        File target = new File(dir, fileName);
        return new DownloadTarget(new FileOutputStream(target), dir.getName());
    }

    private static String guessMimeType(String name) {
        String lower = name == null ? "" : name.toLowerCase(Locale.US);
        if (lower.endsWith(".png")) return "image/png";
        if (lower.endsWith(".jpg") || lower.endsWith(".jpeg")) return "image/jpeg";
        if (lower.endsWith(".pdf")) return "application/pdf";
        if (lower.endsWith(".mp4")) return "video/mp4";
        if (lower.endsWith(".mp3")) return "audio/mpeg";
        if (lower.endsWith(".txt")) return "text/plain";
        return "application/octet-stream";
    }
}
