package local.kzvk.android;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RectF;
import android.graphics.Shader;
import android.util.AttributeSet;
import android.util.TypedValue;
import android.view.MotionEvent;
import android.view.View;
import android.view.animation.DecelerateInterpolator;

public final class MiniToggleView extends View {
    public interface OnToggleListener { void onToggled(boolean checked); }

    private static final int TRACK_OFF=0xFF1B2A42,STROKE_OFF=0xFF2A3D58;
    private static final int TRACK_ON=0xFF123324,STROKE_ON=0xFF1F5C40;
    private static final int THUMB_OFF=0xFF64789A;
    private static final int THUMB_ON_TOP=0xFF34D399,THUMB_ON_BOTTOM=0xFF0E9F6E;

    private final Paint trackPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint strokePaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint thumbPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF trackRect=new RectF();
    private float anim=0f;
    private boolean checked=false;
    private ValueAnimator animator;
    private OnToggleListener listener;

    public MiniToggleView(Context c){this(c,null);}
    public MiniToggleView(Context c,AttributeSet a){
        super(c,a);
        setClickable(true);setFocusable(true);
        setLayerType(LAYER_TYPE_SOFTWARE,null);
        strokePaint.setStyle(Paint.Style.STROKE);
        setContentDescription("Выключено");
    }

    public void setOnToggleListener(OnToggleListener value){listener=value;}
    public boolean isChecked(){return checked;}
    public void setChecked(boolean value,boolean animate){
        if(checked==value)return;
        checked=value;
        setContentDescription(value?"Включено":"Выключено");
        if(animator!=null)animator.cancel();
        if(!animate){anim=value?1f:0f;invalidate();return;}
        animator=ValueAnimator.ofFloat(anim,value?1f:0f);
        animator.setDuration(180);
        animator.setInterpolator(new DecelerateInterpolator());
        animator.addUpdateListener(a->{anim=(float)a.getAnimatedValue();invalidate();});
        animator.start();
    }

    private float dp(float v){return TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP,v,getResources().getDisplayMetrics());}

    @Override protected void onDraw(Canvas cv){
        float w=getWidth(),h=getHeight();
        if(w<=0||h<=0)return;
        float inset=dp(1);
        float radius=h/2f;
        trackRect.set(inset,inset,w-inset,h-inset);
        trackPaint.setShader(null);
        trackPaint.setColor(lerp(TRACK_OFF,TRACK_ON,anim));
        cv.drawRoundRect(trackRect,radius,radius,trackPaint);
        strokePaint.setStrokeWidth(dp(1));
        strokePaint.setColor(lerp(STROKE_OFF,STROKE_ON,anim));
        cv.drawRoundRect(trackRect,radius,radius,strokePaint);
        float thumbRadius=h/2f-dp(4);
        float minX=dp(4)+thumbRadius,maxX=w-dp(4)-thumbRadius;
        float cx=minX+(maxX-minX)*anim,cy=h/2f;
        thumbPaint.setShader(null);
        if(anim>0.02f){
            thumbPaint.setShader(new LinearGradient(0,cy-thumbRadius,0,cy+thumbRadius,THUMB_ON_TOP,THUMB_ON_BOTTOM,Shader.TileMode.CLAMP));
            thumbPaint.setShadowLayer(dp(5),0,dp(1),withAlpha(0xFF34D399,0x66));
        } else {
            thumbPaint.setColor(THUMB_OFF);
        }
        cv.drawCircle(cx,cy,thumbRadius,thumbPaint);
        thumbPaint.clearShadowLayer();
    }

    private void animateScale(float target){
        ValueAnimator v=ValueAnimator.ofFloat(getScaleX(),target);v.setDuration(120);
        v.addUpdateListener(a->{float s=(float)a.getAnimatedValue();setScaleX(s);setScaleY(s);});v.start();
    }
    @Override public boolean onTouchEvent(MotionEvent e){
        int action=e.getActionMasked();
        if(action==MotionEvent.ACTION_DOWN){animateScale(0.94f);return true;}
        if(action==MotionEvent.ACTION_CANCEL){animateScale(1f);return true;}
        if(action==MotionEvent.ACTION_UP){
            animateScale(1f);performClick();
            setChecked(!checked,true);
            if(listener!=null)listener.onToggled(checked);
            return true;
        }
        return super.onTouchEvent(e);
    }
    @Override public boolean performClick(){return super.performClick();}

    private static int lerp(int a,int b,float t){
        int ar=(a>>16)&0xff,ag=(a>>8)&0xff,ab=a&0xff;
        int br=(b>>16)&0xff,bg=(b>>8)&0xff,bb=b&0xff;
        return 0xff000000|(Math.round(ar+(br-ar)*t)<<16)|(Math.round(ag+(bg-ag)*t)<<8)|Math.round(ab+(bb-ab)*t);
    }
    private static int withAlpha(int color,int alpha){return (color&0x00ffffff)|(alpha<<24);}
}
