package dev.cushtyui.launcher;

import android.app.Notification;
import android.app.PendingIntent;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.graphics.drawable.Drawable;
import android.os.Bundle;
import android.service.notification.NotificationListenerService;
import android.service.notification.StatusBarNotification;
import java.util.ArrayList;
import java.util.List;

/**
 * The TV's notifications, for the launcher to show. Android runs this while it's turned on under Notification access,
 * and only what Android runs may read them. It keeps nothing: the launcher asks for what there is, and shows it.
 */
public final class Notifications extends NotificationListenerService {
    private static volatile Notifications running;

    /** The one Android runs; null while it's turned off. */
    public static Notifications running() {
        return running;
    }

    @Override
    public void onListenerConnected() {
        running = this;
    }

    @Override
    public void onListenerDisconnected() {
        running = null;
    }

    @Override
    public void onDestroy() {
        running = null;
        super.onDestroy();
    }

    /**
     * Seven texts for each: its key, package, app, title, text, time in milliseconds, and marks (o opens, u updates).
     */
    public List<String> read() {
        List<String> texts = new ArrayList<>();
        StatusBarNotification[] all = getActiveNotifications();
        for (StatusBarNotification each : all) {
            if (!isNews(each, all)) {
                continue;
            }

            Notification notification = each.getNotification();
            Bundle extras = notification.extras;
            String longText = textOf(extras, Notification.EXTRA_BIG_TEXT);
            texts.add(each.getKey());
            texts.add(each.getPackageName());
            texts.add(nameOf(each));
            texts.add(textOf(extras, Notification.EXTRA_TITLE));
            texts.add(longText.isEmpty() ? textOf(extras, Notification.EXTRA_TEXT) : longText);
            texts.add(Long.toString(each.getPostTime()));
            texts.add((notification.contentIntent != null ? "o" : "")
                    + ((notification.flags & Notification.FLAG_ONLY_ALERT_ONCE) != 0 ? "u" : ""));
        }

        return texts;
    }

    /** The icon of the app a notification is from, or null. */
    public Drawable icon(String key) {
        StatusBarNotification found = find(key);
        ApplicationInfo app = found == null ? null : appOf(found);
        return app == null ? null : app.loadIcon(getPackageManager());
    }

    /** Opens what a notification is about; false if it couldn't. */
    public boolean open(String key, Bundle options) {
        StatusBarNotification found = find(key);
        if (found == null || found.getNotification().contentIntent == null) {
            return false;
        }

        try {
            found.getNotification().contentIntent.send(this, 0, null, null, null, null, options);
        } catch (PendingIntent.CanceledException gone) {
            return false;
        }

        if ((found.getNotification().flags & Notification.FLAG_AUTO_CANCEL) != 0) {
            cancelNotification(key);
        }

        return true;
    }

    /**
     * Not what an app has to show while it runs (it can't be cleared), nor a film it recommends, nor one the app asks
     * to keep out of the way, nor the heading of a group whose own are there.
     */
    private boolean isNews(StatusBarNotification each, StatusBarNotification[] all) {
        Notification notification = each.getNotification();
        if (!each.isClearable() || Notification.CATEGORY_RECOMMENDATION.equals(notification.category)
                || each.getPackageName().equals(getPackageName())) {
            return false;
        }

        Ranking ranking = new Ranking();
        if (getCurrentRanking().getRanking(each.getKey(), ranking)
                && ranking.getImportance() <= android.app.NotificationManager.IMPORTANCE_MIN) {
            return false;
        }

        if ((notification.flags & Notification.FLAG_GROUP_SUMMARY) == 0) {
            return true;
        }

        for (StatusBarNotification other : all) {
            if (other != each && other.getGroupKey().equals(each.getGroupKey())) {
                return false;
            }
        }

        return true;
    }

    private StatusBarNotification find(String key) {
        StatusBarNotification[] found = getActiveNotifications(new String[] {key});
        return found.length == 0 ? null : found[0];
    }

    private String nameOf(StatusBarNotification each) {
        ApplicationInfo app = appOf(each);
        return app == null ? each.getPackageName() : app.loadLabel(getPackageManager()).toString();
    }

    /** From the notification itself, which has it even for an app the launcher can't see. */
    private ApplicationInfo appOf(StatusBarNotification each) {
        ApplicationInfo app = each.getNotification().extras.getParcelable("android.appInfo");
        if (app != null) {
            return app;
        }

        try {
            return getPackageManager().getApplicationInfo(each.getPackageName(), 0);
        } catch (PackageManager.NameNotFoundException unseen) {
            return null;
        }
    }

    private static String textOf(Bundle extras, String name) {
        CharSequence text = extras.getCharSequence(name);
        return text == null ? "" : text.toString();
    }
}
