package com.desklink.remote;

import android.animation.Animator;
import android.animation.AnimatorListenerAdapter;
import android.animation.AnimatorSet;
import android.animation.ObjectAnimator;
import android.os.Handler;
import android.os.Looper;
import android.util.TypedValue;
import android.view.View;
import android.view.animation.DecelerateInterpolator;
import android.view.animation.OvershootInterpolator;

public final class StartupAnimator {
    private StartupAnimator() {}

    public static void play(View splashRoot, Runnable onMinDurationComplete) {
        if (splashRoot == null) {
            if (onMinDurationComplete != null) onMinDurationComplete.run();
            return;
        }

        splashRoot.setVisibility(View.VISIBLE);
        splashRoot.setAlpha(1f);
        splashRoot.setScaleX(1f);
        splashRoot.setScaleY(1f);

        View logo = splashRoot.findViewById(R.id.splash_logo);
        View ringOuter = splashRoot.findViewById(R.id.splash_ring_outer);
        View ringInner = splashRoot.findViewById(R.id.splash_ring_inner);
        View title = splashRoot.findViewById(R.id.splash_title);
        View subtitle = splashRoot.findViewById(R.id.splash_subtitle);
        View bar = splashRoot.findViewById(R.id.splash_bar);

        float slidePx = TypedValue.applyDimension(
                TypedValue.COMPLEX_UNIT_DIP, 22, splashRoot.getResources().getDisplayMetrics());

        AnimatorSet set = new AnimatorSet();
        DecelerateInterpolator decel = new DecelerateInterpolator(2.0f);
        OvershootInterpolator overshoot = new OvershootInterpolator(1.35f);

        if (logo != null) {
            logo.setAlpha(0f);
            logo.setScaleX(0.60f);
            logo.setScaleY(0.60f);
            ObjectAnimator la = ObjectAnimator.ofFloat(logo, "alpha", 0f, 1f).setDuration(260);
            ObjectAnimator lsx = ObjectAnimator.ofFloat(logo, "scaleX", 0.60f, 1f).setDuration(420);
            ObjectAnimator lsy = ObjectAnimator.ofFloat(logo, "scaleY", 0.60f, 1f).setDuration(420);
            lsx.setInterpolator(overshoot);
            lsy.setInterpolator(overshoot);
            set.playTogether(la, lsx, lsy);
        }

        if (ringOuter != null) {
            ringOuter.setAlpha(0.72f);
            ringOuter.setScaleX(0.68f);
            ringOuter.setScaleY(0.68f);
            ObjectAnimator ra = ObjectAnimator.ofFloat(ringOuter, "alpha", 0.72f, 0f).setDuration(720);
            ObjectAnimator rsx = ObjectAnimator.ofFloat(ringOuter, "scaleX", 0.68f, 1.48f).setDuration(720);
            ObjectAnimator rsy = ObjectAnimator.ofFloat(ringOuter, "scaleY", 0.68f, 1.48f).setDuration(720);
            ra.setInterpolator(decel);
            rsx.setInterpolator(decel);
            rsy.setInterpolator(decel);
            set.playTogether(ra, rsx, rsy);
        }

        if (ringInner != null) {
            ringInner.setAlpha(0.55f);
            ringInner.setScaleX(0.72f);
            ringInner.setScaleY(0.72f);
            ObjectAnimator ia = ObjectAnimator.ofFloat(ringInner, "alpha", 0.55f, 0f).setDuration(600);
            ObjectAnimator isx = ObjectAnimator.ofFloat(ringInner, "scaleX", 0.72f, 1.32f).setDuration(600);
            ObjectAnimator isy = ObjectAnimator.ofFloat(ringInner, "scaleY", 0.72f, 1.32f).setDuration(600);
            ia.setStartDelay(90);
            isx.setStartDelay(90);
            isy.setStartDelay(90);
            ia.setInterpolator(decel);
            isx.setInterpolator(decel);
            isy.setInterpolator(decel);
            set.playTogether(ia, isx, isy);
        }

        if (title != null) {
            title.setAlpha(0f);
            title.setTranslationY(slidePx);
            ObjectAnimator ta = ObjectAnimator.ofFloat(title, "alpha", 0f, 1f).setDuration(300);
            ObjectAnimator ty = ObjectAnimator.ofFloat(title, "translationY", slidePx, 0f).setDuration(320);
            ta.setStartDelay(120);
            ty.setStartDelay(120);
            ty.setInterpolator(decel);
            set.playTogether(ta, ty);
        }

        if (subtitle != null) {
            subtitle.setAlpha(0f);
            subtitle.setTranslationY(slidePx * 0.75f);
            ObjectAnimator sa = ObjectAnimator.ofFloat(subtitle, "alpha", 0f, 1f).setDuration(300);
            ObjectAnimator sy = ObjectAnimator.ofFloat(subtitle, "translationY", slidePx * 0.75f, 0f).setDuration(320);
            sa.setStartDelay(200);
            sy.setStartDelay(200);
            sy.setInterpolator(decel);
            set.playTogether(sa, sy);
        }

        if (bar != null) {
            bar.setPivotX(0f);
            bar.setScaleX(0f);
            ObjectAnimator bsx = ObjectAnimator.ofFloat(bar, "scaleX", 0f, 1f).setDuration(520);
            bsx.setStartDelay(210);
            bsx.setInterpolator(decel);
            set.playTogether(bsx);
        }

        set.start();

        if (onMinDurationComplete != null) {
            new Handler(Looper.getMainLooper()).postDelayed(onMinDurationComplete, 850);
        }
    }

    public static void dismiss(View splashRoot, Runnable onDone) {
        if (splashRoot == null || splashRoot.getVisibility() != View.VISIBLE) {
            if (onDone != null) onDone.run();
            return;
        }

        splashRoot.animate()
                .alpha(0f)
                .scaleX(1.06f)
                .scaleY(1.06f)
                .setDuration(260)
                .setInterpolator(new DecelerateInterpolator(1.6f))
                .setListener(new AnimatorListenerAdapter() {
                    @Override
                    public void onAnimationEnd(Animator animation) {
                        splashRoot.animate().setListener(null);
                        splashRoot.setVisibility(View.GONE);
                        if (onDone != null) onDone.run();
                    }
                })
                .start();
    }
}
