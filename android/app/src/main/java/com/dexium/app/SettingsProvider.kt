package com.dexium.app

import android.content.ContentProvider
import android.content.ContentValues
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.Binder
import android.os.Process

/**
 * Read-only view of the engine settings for the engine itself when the PC starts it over USB
 * (`content query --uri content://com.dexium.app.settings/engine`, as the shell user).
 * Only the shell user, root and this app may read it. No keys or secrets are exposed.
 */
class SettingsProvider : ContentProvider() {
    override fun onCreate() = true

    override fun query(uri: Uri, projection: Array<out String>?, selection: String?, selectionArgs: Array<out String>?, sortOrder: String?): Cursor? {
        val caller = Binder.getCallingUid()
        if (caller != SHELL_UID && caller != Process.ROOT_UID && caller != Process.myUid()) return null
        val settings = AppSettings(context!!)
        val cursor = MatrixCursor(arrayOf("key", "value"))
        settings.engineSettings().forEach { (k, v) -> cursor.addRow(arrayOf(k, v)) }
        cursor.addRow(arrayOf("phoneName", settings.phoneName))
        cursor.addRow(arrayOf("phoneId", settings.phoneId))
        return cursor
    }

    override fun getType(uri: Uri): String? = null
    override fun insert(uri: Uri, values: ContentValues?): Uri? = null
    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<out String>?) = 0
    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<out String>?) = 0

    private companion object {
        const val SHELL_UID = 2000
    }
}
