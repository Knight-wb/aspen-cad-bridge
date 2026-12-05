using System.Collections.Generic;

namespace CadPilot.Core.Models
{
    /// <summary>
    /// 双宿主统一矢量图元接收器接口：使参数化工程构件库可在 ObjectARX 数据库事务与独立矢量画布之间零差异共用同一份实现。
    /// </summary>
    public interface ICadPrimitiveSink
    {
        double Scale { get; }
        string DomainStyle { get; }

        void AddLine(double x1, double y1, double x2, double y2, string layer, short colorIndex);
        void AddPolyline(IList<Pt2> pts, bool closed, string layer, double globalWidth, short colorIndex);
        void AddRect(double minX, double minY, double maxX, double maxY, string layer, double globalWidth, short colorIndex);
        void AddCircle(double cx, double cy, double radius, string layer, short colorIndex);
        void AddArc(double cx, double cy, double radius, double startDeg, double endDeg, string layer, short colorIndex);
        void AddEllipse(double cx, double cy, double rx, double ry, double rotDeg, string layer, short colorIndex);
        void AddSolidTriangle(Pt2 tip, Pt2 b1, Pt2 b2, string layer, short colorIndex);
        void AddText(string text, double x, double y, double height, string align, string layer, double rotDeg, short colorIndex, bool protectedTableText);
        void AddLinearDim(Pt2 p1, Pt2 p2, double offset, string direction, string overrideText);

        void RegisterProtectedZone(Box2 zone);
        void RegisterAnchor(string key, Pt2 pt);
        void RegisterObstacle(Box2 box);
    }
}
