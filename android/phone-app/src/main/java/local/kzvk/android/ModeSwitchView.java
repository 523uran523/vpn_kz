package local.kzvk.android;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RectF;
import android.graphics.Shader;
import android.text.TextPaint;
import android.util.AttributeSet;
import android.util.TypedValue;
import android.view.MotionEvent;
import android.view.View;
import android.view.animation.DecelerateInterpolator;

public final class ModeSwitchView extends View {
    public interface OnModeSelectedListener { void onModeSelected(String mode); }

    private static final String[] MODES={"KZ","VK"};
    private static final int[] TOP={0xFF34D399,0xFF4C8DFF};
    private static final int[] BOTTOM={0xFF0E9F6E,0xFF2563EB};
    private static final int[] GLOW={0xFF22C77E,0xFF3B82F6};
    private static final int TRACK_TOP=0xFF0D182A,TRACK_BOTTOM=0xFF17263D,TRACK_STROKE=0xFF2A3D58;
    private static final int TEXT_IDLE=0xFF8FA6C4,TEXT_ACTIVE=0xFFFFFFFF;
    private static final int DOT_READY=0xFF4ADE80,DOT_LIVE=0xFF8CF7BE,DOT_MISSING=0xFF3D4F69;

    private final Paint trackPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint strokePaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint thumbPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint dotPaint=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final TextPaint labelPaint=new TextPaint(Paint.ANTI_ALIAS_FLAG);
    private final RectF trackRect=new RectF();
    private final RectF thumbRect=new RectF();
    private final boolean[] available={false,false};
    private int activeIndex=0;
    private float animPos=0f;
    private boolean connected=false;
    private ValueAnimator positionAnimator,scaleAnimator;
    private OnModeSelectedListener listener;

    public ModeSwitchView(Context context){this(context,null);}
    public ModeSwitchView(Context context,AttributeSet attrs){
        super(context,attrs);
        setClickable(true);setFocusable(true);
        setLayerType(LAYER_TYPE_SOFTWARE,null);
        strokePaint.setStyle(Paint.Style.STROKE);
        labelPaint.setTextAlign(Paint.Align.CENTER);
        labelPaint.setTypeface(android.graphics.Typeface.create("sans-serif-medium",android.graphics.Typeface.NORMAL));
        labelPaint.setTextSize(TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_SP,13.5f,getResources().getDisplayMetrics()));
        labelPaint.setLetterSpacing(0.05f);
        setContentDescription("Режим: "+MODES[activeIndex]);
    }

    public void setOnModeSelectedListener(OnModeSelectedListener value){listener=value;}
    public void setAvailability(boolean kz,boolean vk){
        if(available[0]==kz&&available[1]==vk)return;
        available[0]=kz;available[1]=vk;invalidate();
    }
    public void setConnected(boolean value){if(connected==value)return;connected=value;invalidate();}
    public void setMode(String mode,boolean animate){
        int index="VK".equalsIgnoreCase(mode)?1:0;
        if(index==activeIndex)return;
        activeIndex=index;
        setContentDescription("Режим: "+MODES[index]);
        if(!animate){animPos=index;invalidate();return;}
        if(positionAnimator!=null)positionAnimator.cancel();
        positionAnimator=ValueAnimator.ofFloat(animPos,index);
        positionAnimator.setDuration(220);
        positionAnimator.setInterpolator(new DecelerateInterpolator());
        positionAnimator.addUpdateListener(a->{animPos=(float)a.getAnimatedValue();invalidate();});
        positionAnimator.start();
    }

    private float dp(float value){return TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP,value,getResources().getDisplayMetrics());}

    @Override protected void onDraw(Canvas cv){
        float w=getWidth(),h=getHeight();
        if(w<=0||h<=0)return;
        float pad=dp(4);
        float trackRadius=Math.min(h/2f,dp(26));
        trackRect.set(dp(1),dp(1),w-dp(1),h-dp(1));
        trackPaint.setShader(new LinearGradient(0,trackRect.top,0,trackRect.bottom,TRACK_TOP,TRACK_BOTTOM,Shader.TileMode.CLAMP));
        cv.drawRoundRect(trackRect,trackRadius,trackRadius,trackPaint);
        strokePaint.setStrokeWidth(dp(1));strokePaint.setColor(TRACK_STROKE);
        cv.drawRoundRect(trackRect,trackRadius,trackRadius,strokePaint);

        float segW=(w-pad*2)/2f;
        float left=pad+animPos*segW;
        float thumbRadius=Math.min((h-pad*2)/2f,dp(22));
        thumbRect.set(left+dp(1),pad+dp(1),left+segW-dp(1),h-pad-dp(1));
        int top=lerp(TOP[0],TOP[1],animPos),bottom=lerp(BOTTOM[0],BOTTOM[1],animPos),glow=lerp(GLOW[0],GLOW[1],animPos);
        thumbPaint.setShader(new LinearGradient(0,thumbRect.top,0,thumbRect.bottom,top,bottom,Shader.TileMode.CLAMP));
        thumbPaint.setShadowLayer(dp(9),0,dp(3),withAlpha(glow,0x73));
        cv.drawRoundRect(thumbRect,thumbRadius,thumbRadius,thumbPaint);
        thumbPaint.clearShadowLayer();

        float cy=h/2f;
        float baseline=cy-(labelPaint.descent()+labelPaint.ascent())/2f;
        float dotRadius=dp(3.2f);
        for(int i=0;i<2;i++){
            float emphasis=1f-Math.min(1f,Math.abs(animPos-i));
            labelPaint.setColor(lerp(TEXT_IDLE,TEXT_ACTIVE,emphasis));
            labelPaint.setFakeBoldText(emphasis>0.5f);
            float centerX=pad+segW*(i+0.5f);
            float textWidth=labelPaint.measureText(MODES[i]);
            float groupWidth=textWidth+dp(9)+dotRadius*2;
            float labelX=centerX-groupWidth/2f+textWidth/2f;
            cv.drawText(MODES[i],labelX,baseline,labelPaint);
            float dotX=labelX+textWidth/2f+dp(9)+dotRadius;
            boolean live=connected&&i==activeIndex&&available[i];
            dotPaint.setShader(null);
            if(live){dotPaint.setColor(DOT_LIVE);dotPaint.setShadowLayer(dp(6),0,0,withAlpha(0xFF34D399,0xAA));}
            else if(available[i]){dotPaint.setColor(DOT_READY);dotPaint.clearShadowLayer();}
            else {dotPaint.setColor(DOT_MISSING);dotPaint.clearShadowLayer();}
            cv.drawCircle(dotX,cy,dotRadius,dotPaint);
            dotPaint.clearShadowLayer();
        }
    }

    private void animateScale(float target){
        if(scaleAnimator!=null)scaleAnimator.cancel();
        scaleAnimator=ValueAnimator.ofFloat(getScaleX(),target);scaleAnimator.setDuration(110);
        scaleAnimator.addUpdateListener(a->{float s=(float)a.getAnimatedValue();setScaleX(s);setScaleY(s);});scaleAnimator.start();
    }
    @Override public boolean onTouchEvent(MotionEvent e){
        int action=e.getActionMasked();
        if(action==MotionEvent.ACTION_DOWN){animateScale(0.96f);return true;}
        if(action==MotionEvent.ACTION_CANCEL){animateScale(1f);return true;}
        if(action==MotionEvent.ACTION_UP){
            animateScale(1f);performClick();
            int index=e.getX()<getWidth()/2f?0:1;
            if(index!=activeIndex){
                setMode(MODES[index],true);
                if(listener!=null)listener.onModeSelected(MODES[index]);
            }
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
