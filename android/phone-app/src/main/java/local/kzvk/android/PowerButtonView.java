package local.kzvk.android;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RadialGradient;
import android.graphics.RectF;
import android.graphics.Shader;
import android.util.AttributeSet;
import android.view.MotionEvent;
import android.view.View;

public final class PowerButtonView extends View {
    private static final int OFF_TOP=0xFF465875,OFF_BOTTOM=0xFF22304A;
    private static final int ON_TOP=0xFF3ED38B,ON_BOTTOM=0xFF0F8A5A;
    private static final int OFF_GLOW=0xFF3A6FB0,ON_GLOW=0xFF25C77E;
    private final Paint glowPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint facePaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint ringPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint iconPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF arcRect=new RectF();
    private float anim=0f;
    private boolean active=false;

    public PowerButtonView(Context c){this(c,null);}
    public PowerButtonView(Context c,AttributeSet a){
        super(c,a);
        setClickable(true);setFocusable(true);
        ringPaint.setStyle(Paint.Style.STROKE);
        iconPaint.setStyle(Paint.Style.STROKE);iconPaint.setStrokeCap(Paint.Cap.ROUND);iconPaint.setColor(Color.WHITE);
    }

    public void setActive(boolean value){if(active==value)return;active=value;animateColor(active?1f:0f);}
    public boolean isActive(){return active;}

    private void animateColor(float target){
        ValueAnimator v=ValueAnimator.ofFloat(anim,target);v.setDuration(340);
        v.addUpdateListener(a->{anim=(float)a.getAnimatedValue();invalidate();});v.start();
    }
    private void animateScale(float target){
        ValueAnimator v=ValueAnimator.ofFloat(getScaleX(),target);v.setDuration(120);
        v.addUpdateListener(a->{float s=(float)a.getAnimatedValue();setScaleX(s);setScaleY(s);});v.start();
    }
    @Override public boolean onTouchEvent(MotionEvent e){
        int a=e.getActionMasked();
        if(a==MotionEvent.ACTION_DOWN)animateScale(0.93f);
        else if(a==MotionEvent.ACTION_UP||a==MotionEvent.ACTION_CANCEL)animateScale(1f);
        return super.onTouchEvent(e);
    }

    @Override protected void onDraw(Canvas cv){
        super.onDraw(cv);
        float w=getWidth(),h=getHeight();float size=Math.min(w,h);
        float cx=w/2f,cy=h/2f,r=size*0.33f;
        int top=lerp(OFF_TOP,ON_TOP,anim),bottom=lerp(OFF_BOTTOM,ON_BOTTOM,anim);
        int glowColor=withAlpha(lerp(OFF_GLOW,ON_GLOW,anim),0x4D);
        glowPaint.setShader(new RadialGradient(cx,cy,r*1.7f,new int[]{glowColor,Color.TRANSPARENT},new float[]{0.35f,1f},Shader.TileMode.CLAMP));
        cv.drawCircle(cx,cy,r*1.7f,glowPaint);
        facePaint.setShader(new LinearGradient(0,cy-r,0,cy+r,top,bottom,Shader.TileMode.CLAMP));
        cv.drawCircle(cx,cy,r,facePaint);
        ringPaint.setStrokeWidth(size*0.013f);ringPaint.setColor(withAlpha(0xFFFFFF,0x26));
        cv.drawCircle(cx,cy,r-ringPaint.getStrokeWidth()/2f,ringPaint);
        float ir=r*0.5f;
        arcRect.set(cx-ir,cy-ir,cx+ir,cy+ir);
        iconPaint.setStrokeWidth(r*0.15f);
        cv.drawArc(arcRect,-58f,296f,false,iconPaint);
        cv.drawLine(cx,cy-ir*1.3f,cx,cy-ir*0.05f,iconPaint);
    }
    private static int lerp(int a,int b,float t){
        int ar=(a>>16)&0xff,ag=(a>>8)&0xff,ab=a&0xff;
        int br=(b>>16)&0xff,bg=(b>>8)&0xff,bb=b&0xff;
        return 0xff000000|(Math.round(ar+(br-ar)*t)<<16)|(Math.round(ag+(bg-ag)*t)<<8)|Math.round(ab+(bb-ab)*t);
    }
    private static int withAlpha(int color,int alpha){return (color&0x00ffffff)|(alpha<<24);}
}
