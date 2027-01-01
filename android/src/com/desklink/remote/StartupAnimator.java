package com.desklink.remote;

import android.animation.Animator;
import android.animation.AnimatorListenerAdapter;
import android.animation.AnimatorSet;
import android.animation.Keyframe;
import android.animation.ObjectAnimator;
import android.animation.PropertyValuesHolder;
import android.os.Handler;
import android.os.Looper;
import android.util.TypedValue;
import android.view.View;
import android.view.animation.AccelerateDecelerateInterpolator;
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

        View beamGroup = splashRoot.findViewById(R.id.splash_beam_group);
        View flash = splashRoot.findViewById(R.id.splash_flash);
        View waveBlue = splashRoot.findViewById(R.id.splash_wave_blue);
        View waveMint = splashRoot.findViewById(R.id.splash_wave_mint);
        View logo = splashRoot.findViewById(R.id.splash_logo);
        View title = splashRoot.findViewById(R.id.splash_title);
        View bar = splashRoot.findViewById(R.id.splash_bar);
        View subtitle = splashRoot.findViewById(R.id.splash_subtitle);

        float slidePx = TypedValue.applyDimension(
                TypedValue.COMPLEX_UNIT_DIP, 18, splashRoot.getResources().getDisplayMetrics());
        float screenW = splashRoot.getResources().getDisplayMetrics().widthPixels;
        if (screenW <= 0) screenW = 1080f;

        DecelerateInterpolator decel = new DecelerateInterpolator(2.0f);
        AccelerateDecelerateInterpolator accelDecel = new AccelerateDecelerateInterpolator();
        OvershootInterpolator overshoot = new OvershootInterpolator(1.45f);

        AnimatorSet set = new AnimatorSet();

        // Beat 1 (0-420ms): Horizontal neon light beam sweep
        if (beamGroup != null) {
            beamGroup.setTranslationX(-screenW);
            beamGroup.setAlpha(0f);
            ObjectAnimator bx = ObjectAnimator.ofFloat(beamGroup, "translationX", -screenW, screenW).setDuration(420);
            bx.setInterpolator(accelDecel);

            Keyframe k0 = Keyframe.ofFloat(0f, 0f);
            Keyframe k1 = Keyframe.ofFloat(0.35f, 1f);
            Keyframe k2 = Keyframe.ofFloat(1f, 0f);
            PropertyValuesHolder pvhAlpha = PropertyValuesHolder.ofKeyframe("alpha", k0, k1, k2);
            ObjectAnimator ba = ObjectAnimator.ofPropertyValuesHolder(beamGroup, pvhAlpha).setDuration(420);
            set.playTogether(bx, ba);
        }

        // Beat 2 (190-880ms): Core flash + dual blue/mint shockwaves + spring emblem pop
        if (flash != null) {
            flash.setAlpha(0f);
            flash.setScaleX(0.2f);
            flash.setScaleY(0.2f);
            ObjectAnimator fsx = ObjectAnimator.ofFloat(flash, "scaleX", 0.2f, 2.1f).setDuration(520);
            ObjectAnimator fsy = ObjectAnimator.ofFloat(flash, "scaleY", 0.2f, 2.1f).setDuration(520);
            fsx.setStartDelay(190);
            fsy.setStartDelay(190);
            fsx.setInterpolator(decel);
            fsy.setInterpolator(decel);

            Keyframe fk0 = Keyframe.ofFloat(0f, 0f);
            Keyframe fk1 = Keyframe.ofFloat(0.18f, 0.95f);
            Keyframe fk2 = Keyframe.ofFloat(1f, 0f);
            ObjectAnimator fa = ObjectAnimator.ofPropertyValuesHolder(
                    flash, PropertyValuesHolder.ofKeyframe("alpha", fk0, fk1, fk2)).setDuration(520);
            fa.setStartDelay(190);
            set.playTogether(fsx, fsy, fa);
        }

        if (waveBlue != null) {
            waveBlue.setAlpha(0f);
            waveBlue.setScaleX(0.48f);
            waveBlue.setScaleY(0.48f);
            ObjectAnimator wbsx = ObjectAnimator.ofFloat(waveBlue, "scaleX", 0.48f, 2.45f).setDuration(680);
            ObjectAnimator wbsy = ObjectAnimator.ofFloat(waveBlue, "scaleY", 0.48f, 2.45f).setDuration(680);
            ObjectAnimator wba = ObjectAnimator.ofFloat(waveBlue, "alpha", 0.9f, 0f).setDuration(680);
            wbsx.setStartDelay(200);
            wbsy.setStartDelay(200);
            wba.setStartDelay(200);
            wbsx.setInterpolator(decel);
            wbsy.setInterpolator(decel);
            wba.setInterpolator(decel);
            set.playTogether(wbsx, wbsy, wba);
        }

        if (waveMint != null) {
            waveMint.setAlpha(0f);
            waveMint.setScaleX(0.48f);
            waveMint.setScaleY(0.48f);
            ObjectAnimator wmsx = ObjectAnimator.ofFloat(waveMint, "scaleX", 0.48f, 2.15f).setDuration(640);
            ObjectAnimator wmsy = ObjectAnimator.ofFloat(waveMint, "scaleY", 0.48f, 2.15f).setDuration(640);
            ObjectAnimator wma = ObjectAnimator.ofFloat(waveMint, "alpha", 0.85f, 0f).setDuration(640);
            wmsx.setStartDelay(295);
            wmsy.setStartDelay(295);
            wma.setStartDelay(295);
            wmsx.setInterpolator(decel);
            wmsy.setInterpolator(decel);
            wma.setInterpolator(decel);
            set.playTogether(wmsx, wmsy, wma);
        }

        if (logo != null) {
            logo.setAlpha(0f);
            logo.setScaleX(0.50f);
            logo.setScaleY(0.50f);
            ObjectAnimator la = ObjectAnimator.ofFloat(logo, "alpha", 0f, 1f).setDuration(240);
            ObjectAnimator lsx = ObjectAnimator.ofFloat(logo, "scaleX", 0.50f, 1f).setDuration(420);
            ObjectAnimator lsy = ObjectAnimator.ofFloat(logo, "scaleY", 0.50f, 1f).setDuration(420);
            la.setStartDelay(210);
            lsx.setStartDelay(210);
            lsy.setStartDelay(210);
            lsx.setInterpolator(overshoot);
            lsy.setInterpolator(overshoot);
            set.playTogether(la, lsx, lsy);
        }

        // Beat 3 (330-780ms): Brand title + center-expanding neon bar
        if (title != null) {
            title.setAlpha(0f);
            title.setTranslationY(slidePx);
            ObjectAnimator ta = ObjectAnimator.ofFloat(title, "alpha", 0f, 1f).setDuration(300);
            ObjectAnimator ty = ObjectAnimator.ofFloat(title, "translationY", slidePx, 0f).setDuration(320);
            ta.setStartDelay(330);
            ty.setStartDelay(330);
            ty.setInterpolator(decel);
            set.playTogether(ta, ty);
        }

        if (bar != null) {
            bar.setAlpha(0f);
            bar.setScaleX(0f);
            float barW = TypedValue.applyDimension(
                    TypedValue.COMPLEX_UNIT_DIP, 164, splashRoot.getResources().getDisplayMetrics());
            bar.setPivotX(barW * 0.5f);
            ObjectAnimator ba2 = ObjectAnimator.ofFloat(bar, "alpha", 0f, 1f).setDuration(140);
            ObjectAnimator bsx = ObjectAnimator.ofFloat(bar, "scaleX", 0f, 1f).setDuration(380);
            ba2.setStartDelay(380);
            bsx.setStartDelay(380);
            bsx.setInterpolator(decel);
            set.playTogether(ba2, bsx);
        }

        if (subtitle != null) {
            subtitle.setAlpha(0f);
            subtitle.setTranslationY(slidePx * 0.65f);
            ObjectAnimator sa = ObjectAnimator.ofFloat(subtitle, "alpha", 0f, 1f).setDuration(280);
            ObjectAnimator sy = ObjectAnimator.ofFloat(subtitle, "translationY", slidePx * 0.65f, 0f).setDuration(300);
            sa.setStartDelay(420);
            sy.setStartDelay(420);
            sy.setInterpolator(decel);
            set.playTogether(sa, sy);
        }

        set.start();

        if (onMinDurationComplete != null) {
            new Handler(Looper.getMainLooper()).postDelayed(onMinDurationComplete, 920);
        }
    }

    public static void dismiss(View splashRoot, Runnable onDone) {
        dismiss(splashRoot, null, onDone);
    }

    public static void dismiss(View splashRoot, View contentUnderneath, Runnable onDone) {
        if (splashRoot == null || splashRoot.getVisibility() != View.VISIBLE) {
            if (contentUnderneath != null) {
                contentUnderneath.setAlpha(1f);
                contentUnderneath.setScaleX(1f);
                contentUnderneath.setScaleY(1f);
            }
            if (onDone != null) onDone.run();
            return;
        }

        if (contentUnderneath != null) {
            contentUnderneath.setAlpha(0f);
            contentUnderneath.setScaleX(0.94f);
            contentUnderneath.setScaleY(0.94f);
            contentUnderneath.animate()
                    .alpha(1f)
                    .scaleX(1f)
                    .scaleY(1f)
                    .setDuration(340)
                    .setInterpolator(new DecelerateInterpolator(2.0f))
                    .start();
        }

        splashRoot.animate()
                .alpha(0f)
                .scaleX(1.24f)
                .scaleY(1.24f)
                .setDuration(300)
                .setInterpolator(new AccelerateDecelerateInterpolator())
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
