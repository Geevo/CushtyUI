package dev.cushtyui.launcher;

import android.app.Activity;
import android.os.SystemClock;

/**
 * Opens the TV's list of open apps from the launcher, without the launcher on it. Android lists whatever is in front,
 * even what asks to be left out, but not an activity that is closing. So this one, which can't be seen, comes in front
 * and closes, and the list is read while it does.
 */
public final class OpenApps extends Activity {
    private static final long READ_BY = 250; // Android waits 500 ms for an activity to pause

    @Override
    protected void onResume() {
        super.onResume();
        finish();
        overridePendingTransition(0, 0);
    }

    @Override
    protected void onPause() {
        super.onPause();
        HomeButton.showOpenApps();
        SystemClock.sleep(READ_BY); // the launcher draws on a thread of its own
    }
}
