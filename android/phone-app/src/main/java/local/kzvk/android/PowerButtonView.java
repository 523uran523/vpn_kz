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
    private static final int OFF_TOP=0xFF17263D,OFF_BOTTOM=0xFF0D182A,OFF_RING=0xFF2A3D58;
    private static final int KZ_TOP=0xFF34D399,KZ_BOTTOM=0xFF0E9F6E,KZ_GLOW=0xFF34D399;
    private static final int VK_TOP=0xFF4C8DFF,VK_BOTTOM=0xFF2563EB,VK_GLOW=0xFF4C8DFF;
    private static final int ERR_TOP=0xFF7F1D2B,ERR_BOTTOM=0xFF4C1119,ERR_RING=0xFFFF737B;

    private final Paint glowPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint facePaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint ringPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint iconPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF arcRect=new RectF();
    private float anim=0f;
    private boolean active=false;
    private boolean vkMode=false;
    private boolean errorState=false;
    private ValueAnimator colorAnim,scaleAnim;

    public PowerButtonView(Context c){this(c,null);}
    public PowerButtonView(Context c,AttributeSet a){
        super(c,a);
        setClickable(true);setFocusable(true);
        ringPaint.setStyle(Paint.Style.STROKE);
        iconPaint.setStyle(Paint.Style.STROKE);iconPaint.setStrokeCap(Paint.Cap.ROUND);iconPaint.setColor(Color.WHITE);
    }

    public void setActive(boolean value){if(active==value)return;active=value;animateColor(active?1f:0f);}
    public void setMode(String mode){
        boolean next="VK".equalsIgnoreCase(mode);
        if(vkMode==next)return;
        vkMode=next;
        invalidate();
    }
    public void setError(boolean value){
        if(errorState==value)return;
        errorState=value;
        invalidate();
    }
    public boolean isActive(){return active;}

    private void animateColor(float target){
        if(colorAnim!=null)colorAnim.cancel();
        colorAnim=ValueAnimator.ofFloat(anim,target);colorAnim.setDuration(280);
        colorAnim.addUpdateListener(a->{anim=(float)a.getAnimatedValue();invalidate();});colorAnim.start();
    }
    private void animateScale(float target){
        if(scaleAnim!=null)scaleAnim.cancel();
        scaleAnim=ValueAnimator.ofFloat(getScaleX(),target);scaleAnim.setDuration(110);
        scaleAnim.addUpdateListener(a->{float s=(float)a.getAnimatedValue();setScaleX(s);setScaleY(s);});scaleAnim.start();
    }
    @Override public boolean onTouchEvent(MotionEvent e){
        int a=e.getActionMasked();
        if(a==MotionEvent.ACTION_DOWN)animateScale(0.94f);
        else if(a==MotionEvent.ACTION_UP||a==MotionEvent.ACTION_CANCEL)animateScale(1f);
        return super.onTouchEvent(e);
    }

    @Override protected void onDraw(Canvas cv){
        super.onDraw(cv);
        float w=getWidth(),h=getHeight();float size=Math.min(w,h);
        if(size<=0)return;
        float cx=w/2f,cy=h/2f,r=size*0.40f;
        int onTop=vkMode?VK_TOP:KZ_TOP;
        int onBottom=vkMode?VK_BOTTOM:KZ_BOTTOM;
        int onGlow=vkMode?VK_GLOW:KZ_GLOW;
        int offTop=errorState?ERR_TOP:OFF_TOP;
        int offBottom=errorState?ERR_BOTTOM:OFF_BOTTOM;
        int offRing=errorState?ERR_RING:OFF_RING;

        int top=lerp(offTop,onTop,anim),bottom=lerp(offBottom,onBottom,anim);
        int ring=lerp(offRing,onGlow,anim);

        if(anim>0.02f||errorState){
            int gColor=errorState&&anim<0.1f?ERR_RING:onGlow;
            int gAlpha=errorState&&anim<0.1f?0x38:Math.round(0x52*anim);
            glowPaint.setShader(new RadialGradient(cx,cy,r*1.22f,new int[]{withAlpha(gColor,gAlpha),withAlpha(gColor,gAlpha/3),Color.TRANSPARENT},new float[]{0f,0.58f,1f},Shader.TileMode.CLAMP));
            cv.drawCircle(cx,cy,r*1.22f,glowPaint);
        }

        facePaint.setShader(new LinearGradient(0,cy-r,0,cy+r,top,bottom,Shader.TileMode.CLAMP));
        cv.drawCircle(cx,cy,r,facePaint);

        float ringW=Math.max(1.5f,size*0.011f);
        ringPaint.setStrokeWidth(ringW);
        ringPaint.setColor(ring);
        cv.drawCircle(cx,cy,r-ringW/2f,ringPaint);

        float ir=r*0.36f;
        arcRect.set(cx-ir,cy-ir+r*0.03f,cx+ir,cy+ir+r*0.03f);
        iconPaint.setStrokeWidth(r*0.105f);
        cv.drawArc(arcRect,-55f,290f,false,iconPaint);
        cv.drawLine(cx,cy-ir*1.22f,cx,cy-ir*0.04f,iconPaint);
    }
    private static int lerp(int a,int b,float t){
        int ar=(a>>16)&0xff,ag=(a>>8)&0xff,ab=a&0xff;
        int br=(b>>16)&0xff,bg=(b>>8)&0xff,bb=b&0xff;
        return 0xff000000|(Math.round(ar+(br-ar)*t)<<16)|(Math.round(ag+(bg-ag)*t)<<8)|Math.round(ab+(bb-ab)*t);
    }
    private static int withAlpha(int color,int alpha){return (color&0x00ffffff)|((alpha&0xff)<<24);}
}
