package com.dexium.engine;

oneway interface IEngineCallback {
    // state: see Engine.STATE_*; message is shown to the user.
    void onState(int state, String message);
}
