package com.nkhub.mobile;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.os.Bundle;
import android.webkit.JavascriptInterface;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.URL;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

/**
 * 奶块中枢 手机独立版
 * 只做三件事：全服在线人数、账号本（本地存储）、物品字典（离线数据）。
 * 箱子内容 / 聊天分析 / 一键上号 需要电脑抓包与窗口操作，手机无法提供。
 */
public class MainActivity extends Activity {

    private WebView web;
    private static volatile String srvJson = "";
    private static volatile long lastFetch = 0;

    @SuppressLint({"SetJavaScriptEnabled", "AddJavascriptInterface"})
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        web = new WebView(this);
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setAllowFileAccess(true);
        s.setAllowContentAccess(true);
        try { s.setAllowFileAccessFromFileURLs(true); } catch (Throwable ignored) { }
        try { s.setAllowUniversalAccessFromFileURLs(true); } catch (Throwable ignored) { }
        s.setUseWideViewPort(true);
        s.setLoadWithOverviewMode(true);
        web.setWebViewClient(new WebViewClient());
        web.addJavascriptInterface(new Bridge(), "NkNative");
        setContentView(web);
        web.loadUrl("file:///android_asset/index.html");

        refreshAsync();
    }

    private class Bridge {
        /** 页面读取缓存的全服数据（可能为空，空时页面用内置快照） */
        @JavascriptInterface
        public String serverList() {
            return srvJson;
        }

        /** 页面请求刷新（异步，不阻塞 UI） */
        @JavascriptInterface
        public void refresh() {
            refreshAsync();
        }
    }

    private void refreshAsync() {
        long now = System.currentTimeMillis();
        if (now - lastFetch < 30_000 && srvJson.length() > 0) return;
        new Thread(new Runnable() {
            @Override public void run() {
                try {
                    HttpURLConnection c = (HttpURLConnection) new URL("https://next.huya.com/serverlist_all").openConnection();
                    c.setConnectTimeout(8000);
                    c.setReadTimeout(8000);
                    c.setRequestProperty("User-Agent", "Mozilla/5.0 (Linux; Android) NkHubMobile");
                    BufferedReader br = new BufferedReader(new InputStreamReader(c.getInputStream(), "UTF-8"));
                    StringBuilder sb = new StringBuilder();
                    String line;
                    while ((line = br.readLine()) != null) sb.append(line);
                    br.close();

                    JSONArray arr = new JSONArray(sb.toString());
                    JSONArray out = new JSONArray();
                    for (int i = 0; i < arr.length(); i++) {
                        JSONObject o = arr.optJSONObject(i);
                        if (o == null) continue;
                        String name = o.optString("name", "").trim();
                        if (name.length() == 0 || name.equals("区服0")) continue;
                        JSONObject r = new JSONObject();
                        r.put("name", name);
                        r.put("online", o.optInt("online_num", 0));
                        out.put(r);
                    }
                    JSONObject root = new JSONObject();
                    root.put("updated", new SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(new Date()));
                    root.put("rows", out);
                    srvJson = root.toString();
                    lastFetch = System.currentTimeMillis();
                } catch (Exception ignored) { }
            }
        }).start();
    }

    @Override
    protected void onDestroy() {
        if (web != null) web.destroy();
        super.onDestroy();
    }
}
