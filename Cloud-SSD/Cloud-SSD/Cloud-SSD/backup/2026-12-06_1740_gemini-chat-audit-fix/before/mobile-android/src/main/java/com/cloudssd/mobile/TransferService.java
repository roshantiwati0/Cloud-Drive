package com.cloudssd.mobile;

import android.app.Notification;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.os.Build;
import android.os.IBinder;

/**
 * Keeps the app's process alive while files are moving, so closing the app does not stop a transfer. Android shows
 * its notification for as long as something is being sent or saved; it stops by itself when the queue is empty.
 */
public class TransferService extends Service {

    static void start(Context c) {
        Intent i = new Intent(c, TransferService.class);
        try {
            if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i);
            else c.startService(i);
        } catch (Exception ignored) {
            // Started from the background where Android does not allow it: the transfer still runs while the app lives.
        }
    }

    static void stopIfIdle(Context c) {
        if (TransferHub.get(c).busy() || OfflinePins.get(c).busy()) return;
        try {
            c.stopService(new Intent(c, TransferService.class));
        } catch (Exception ignored) {
        }
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        Notification n = TransferHub.get(this).builder("Cloud-SSD", Tr.t(this, "Moving files between this phone and the PC…"),
                android.R.drawable.stat_sys_upload).setOngoing(true).build();
        try {
            if (Build.VERSION.SDK_INT >= 29) startForeground(TransferHub.SUMMARY_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC);
            else startForeground(TransferHub.SUMMARY_ID, n);
        } catch (Exception e) {
            stopSelf();
            return START_NOT_STICKY;
        }
        if (!TransferHub.get(this).busy()) stopSelf();
        else keepAwake();
        return START_NOT_STICKY;
    }

    private android.os.PowerManager.WakeLock wake;
    private android.net.wifi.WifiManager.WifiLock wifi;

    /**
     * While files move the phone must not doze and its Wi-Fi (or hotspot) must not go to sleep: with the screen off
     * a big file otherwise stops after a few minutes. Both are let go when the service ends (the queue is empty).
     */
    private void keepAwake() {
        try {
            if (wake == null) {
                android.os.PowerManager pm = (android.os.PowerManager) getSystemService(Context.POWER_SERVICE);
                if (pm != null) {
                    wake = pm.newWakeLock(android.os.PowerManager.PARTIAL_WAKE_LOCK, "cloudssd:transfer");
                    wake.setReferenceCounted(false);
                }
            }
            // Never for ever: Android's own limit for this kind of service is six hours a day.
            if (wake != null) wake.acquire(6 * 60 * 60 * 1000L);
            if (wifi == null) {
                android.net.wifi.WifiManager wm = (android.net.wifi.WifiManager) getApplicationContext().getSystemService(Context.WIFI_SERVICE);
                if (wm != null) {
                    wifi = wm.createWifiLock(android.net.wifi.WifiManager.WIFI_MODE_FULL_HIGH_PERF, "cloudssd:transfer");
                    wifi.setReferenceCounted(false);
                }
            }
            if (wifi != null && !wifi.isHeld()) wifi.acquire();
        } catch (Exception ignored) {
            // No permission on this phone's Android: transfers still run, only without this help.
        }
    }

    @Override
    public void onDestroy() {
        try {
            if (wake != null && wake.isHeld()) wake.release();
        } catch (Exception ignored) {
        }
        try {
            if (wifi != null && wifi.isHeld()) wifi.release();
        } catch (Exception ignored) {
        }
        wake = null;
        wifi = null;
        super.onDestroy();
    }

    /** Android 15 allows a data-sync service six hours a day; after that every transfer is paused and can be retried. */
    @Override
    public void onTimeout(int startId, int fgsType) {
        TransferHub.get(this).pauseAll("Paused by Android (background time used up today) — tap Retry");
        stopSelf();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
