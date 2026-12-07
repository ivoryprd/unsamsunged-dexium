package android.content;

// Copy of the framework's hidden interface, so the engine can listen for clipboard changes.
oneway interface IOnPrimaryClipChangedListener {
    void dispatchPrimaryClipChanged();
}
