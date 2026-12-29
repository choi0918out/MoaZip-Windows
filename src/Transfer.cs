using System;
using System.Diagnostics;

namespace Moa {
    // A job owns its meter. Workers only publish counters. The WPF timer
    // consumes snapshots, so thousands of small files cannot flood the UI.
    internal sealed class Transfer {
        readonly object gate=new object();
        readonly Stopwatch clock=new Stopwatch();
        Rate rate;
        long done,total;
        int finished,count;
        string name,engine,modeLabel,drives,format;
        bool finalizing,creating;
        long packed,source;

        internal void Describe(string type,bool writing,long original=0,long archive=0) {
            lock(gate){
                format=type;creating=writing;source=original;packed=archive;
            }
        }
        internal void Packed(long input,long output) {
            if(input<=0 || output<=0)return;
            lock(gate){source=input;packed=output;}
        }
        internal static string Ratio(long input,long output,bool estimate) {
            if(input<=0 || output<=0)return estimate?"계산 중…":"—";
            double value=100.0*output/input;
            string percent=value<0.05?"0.1% 미만":value.ToString("0.#")+"%";
            return (estimate && value>=0.05?"약 ":"")+percent;
        }
        internal void Begin(Storage route,int threads,int items,string engine,Speed mode) {
            lock(gate) {
                this.engine=engine;
                drives=route.Summary;
                modeLabel=threads>0?Performance.Labels[(int)mode]+"   ·   최대 "+threads+"스레드":"엔진 자동 관리";
                done=total=0;finished=0;name=null;finalizing=false;
                count=items;rate=new Rate();clock.Restart();
            }
        }
        internal void Record(long bytes,long size,string item,int completed) {
            lock(gate) {
                if(finalizing)return;
                total=Math.Max(total,size);
                done=Math.Max(done,bytes);
                finished=Math.Min(count,Math.Max(finished,completed));
                if(!String.IsNullOrEmpty(item))name=item;
            }
        }
        internal void Finish() {lock(gate){finalizing=true;}}
        internal Frame Read() {
            lock(gate){
                if(!clock.IsRunning)return null;
                var elapsed=clock.Elapsed;
                var frame=rate.Sample(elapsed.TotalSeconds,done,total,finished,count,name,engine,finalizing);
                frame.Storage=drives;frame.Mode=modeLabel;frame.Format=format??engine;
                frame.Elapsed=String.Format("{0:00}:{1:00}:{2:00}",(long)elapsed.TotalHours,elapsed.Minutes,elapsed.Seconds);
                frame.RatioLabel=creating?"현재 압축률":"전체 압축률";
                frame.Ratio=Ratio(source,packed,creating && !finalizing);
                return frame;
            }
        }
    }

    internal sealed class Frame {
        internal int Percent;
        internal string Name,Info,Speed,Remaining,Volume,Count,Storage,Mode,Format,Elapsed,RatioLabel,Ratio;
    }

    internal sealed class Rate {
        double last,average,changed;
        long previous;
        static string Duration(double seconds) {
            if(seconds<1)return "1초 미만";
            if(seconds>=86400)return "하루 이상";
            int value=(int)Math.Ceiling(seconds);
            if(value>=3600)return value/3600+"시간 "+value/60%60+"분";
            if(value>=60)return value/60+"분 "+value%60+"초";
            return value+"초";
        }
        internal Frame Sample(double now,long done,long total,int finished,int count,string name,string info,bool closing) {
            // Sample only on new data. Long gaps mute stale estimates.
            if(done>previous && now-last>=0.25) {
                double instant=(done-previous)/(now-last);
                double factor=1-Math.Exp(-(now-last)/1.8);
                average=average==0?instant:average+factor*(instant-average);
                changed=last=now;previous=done;
            }
            bool ready=now>=0.5 && average>0 && now-changed<3;
            double fraction=total>0?(double)done/total:count>0?(double)finished/count:0;
            bool complete=closing || (fraction>=1 && (count==0 || finished==count));
            int percent=complete?100:(int)Math.Min(99,100*fraction);
            string eta=complete?"마무리 중":ready && total>done?Duration((total-done)/average):"계산 중…";
            string speed=ready?Entry.Bytes((long)Math.Min(average,9E18))+"/s":now-changed>=3?"대기 중":"측정 중…";
            return new Frame{Percent=percent,Info=info,Name=closing?"결과를 확인하고 있습니다.":name??"준비 중…",
                Speed=speed,Remaining=eta,Volume=Entry.Bytes(done)+(total>0?" / "+Entry.Bytes(total):""),
                Count=count>0?String.Format("{0:N0} / {1:N0}개 항목",closing?count:finished,count):""};
        }
    }
}
