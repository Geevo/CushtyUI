package dev.cushtyui.launcher;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.AccessibilityServiceInfo;
import android.app.ActivityManager;
import android.app.ActivityManager.RunningAppProcessInfo;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ActivityInfo;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.provider.Settings;
import android.view.KeyEvent;
import android.view.ViewConfiguration;
import android.view.accessibility.AccessibilityEvent;
import java.util.List;

/**
 * Opens the launcher with the Home button, and the TV's own list of open apps with two quick presses. A TV box gives
 * its own launcher a priority no other app can have, so being picked as the home app isn't enough. Android runs this
 * while it's turned on under Accessibility, and is in Java because Android makes it by name. It uses the Home key alone
 * and passes every other on.
 */
public final class HomeButton extends AccessibilityService {
    /** Started with this, it turns itself off; Android lets only the launcher and the system start it. */
    private static final String TURN_OFF = "dev.cushtyui.launcher.TURN_OFF";
    private static final String OPENED_IN_BOOT = "opened in boot";
    private static final long GIVES_UP_FOR = 5000;

    private static volatile HomeButton running;

    private String tvHome = ""; // the activity of the TV's own home screen
    private long returnedAt = -GIVES_UP_FOR;
    private final Handler later = new Handler(Looper.getMainLooper());
    private boolean waits; // the Home button has been let go, and may be pressed again
    private boolean answered; // what this press does is done

    /** The TV's own list, on which an app can be picked or closed; nothing while this is turned off. */
    static void showOpenApps() {
        HomeButton button = running;
        if (button != null) {
            button.returnedAt = -GIVES_UP_FOR; // leaving the list goes by the TV's home screen
            button.performGlobalAction(GLOBAL_ACTION_RECENTS);
        }
    }

    /** Opens the launcher once as it's turned on and once each time the TV starts, not when Android restarts this. */
    @Override
    protected void onServiceConnected() {
        running = this;
        hearTvHome();
        int boot = Settings.Global.getInt(getContentResolver(), Settings.Global.BOOT_COUNT, 0);
        if (kept().getInt(OPENED_IN_BOOT, -1) != boot) {
            kept().edit().putInt(OPENED_IN_BOOT, boot).apply();
            openLauncher();
        }
    }

    /** Asks which home screen the TV came with, as they differ, and hears from that app alone. */
    private void hearTvHome() {
        Intent home = new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME);
        List<ResolveInfo> found = getPackageManager().queryIntentActivities(home, PackageManager.MATCH_DEFAULT_ONLY);
        if (found.isEmpty()) {
            return;
        }

        ActivityInfo first = found.get(0).activityInfo; // the one with the highest priority
        tvHome = first.targetActivity != null ? first.targetActivity : first.name;
        AccessibilityServiceInfo hears = getServiceInfo();
        hears.packageNames = new String[] {first.packageName};
        setServiceInfo(hears);
    }

    @Override
    protected boolean onKeyEvent(KeyEvent event) {
        if (event.getKeyCode() != KeyEvent.KEYCODE_HOME) {
            return false;
        }

        if (event.getAction() == KeyEvent.ACTION_UP) {
            released();
        } else if (event.getRepeatCount() == 0) {
            pressed();
        } else if (!answered) {
            answered = true;
            openLauncher(); // held down
        }

        return true;
    }

    private void pressed() {
        answered = waits;
        if (waits) {
            stopWaiting();
            if (isLauncherInFront()) {
                startActivity(new Intent(this, OpenApps.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
            } else {
                showOpenApps();
            }
        }
    }

    private static boolean isLauncherInFront() {
        RunningAppProcessInfo us = new RunningAppProcessInfo();
        ActivityManager.getMyMemoryState(us);
        return us.importance == RunningAppProcessInfo.IMPORTANCE_FOREGROUND;
    }

    /**
     * The launcher waits for a second press, as Android's own Home does: opened at once, it would come before the app
     * the person is in on the list of open apps.
     */
    private void released() {
        if (!answered) {
            waits = true;
            later.postDelayed(this::pressedOnce, ViewConfiguration.getDoubleTapTimeout());
        }
    }

    private void pressedOnce() {
        waits = false;
        openLauncher();
    }

    private void stopWaiting() {
        waits = false;
        later.removeCallbacksAndMessages(null);
    }

    /**
     * The TV's own home screen has come up some other way. If it does again at once the launcher isn't staying open,
     * and the TV's is left there.
     */
    @Override
    public void onAccessibilityEvent(AccessibilityEvent event) {
        long now = SystemClock.uptimeMillis();
        if (tvHome.contentEquals(event.getClassName() == null ? "" : event.getClassName())
                && now - returnedAt > GIVES_UP_FOR) {
            returnedAt = now;
            openLauncher();
        }
    }

    @Override
    public void onInterrupt() {
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && TURN_OFF.equals(intent.getAction())) {
            disableSelf();
        }

        stopSelf(startId);
        return START_NOT_STICKY;
    }

    @Override
    public boolean onUnbind(Intent intent) {
        running = null;
        stopWaiting();
        kept().edit().remove(OPENED_IN_BOOT).apply();
        return super.onUnbind(intent);
    }

    private SharedPreferences kept() {
        return getSharedPreferences("home button", MODE_PRIVATE);
    }

    private void openLauncher() {
        startActivity(new Intent(Intent.ACTION_MAIN)
                .setClassName(this, "android.app.NativeActivity")
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
    }
}
